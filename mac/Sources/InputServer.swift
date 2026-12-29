import Foundation
import Network

/// Receives mouse and keyboard messages from the paired PC and replays them on this Mac.
final class InputServer {
    enum State {
        case notShared
        case needsPermission
        case connected
        case failed(reason: String)
    }

    private enum MessageType {
        static let enter: UInt8 = 10
        static let move: UInt8 = 11
        static let button: UInt8 = 12
        static let scroll: UInt8 = 13
        static let key: UInt8 = 14
        static let leave: UInt8 = 15
        static let heartbeat: UInt8 = 16
        static let status: UInt8 = 20
        static let controlReturned: UInt8 = 21
    }

    private let pairingCode: String
    private let onStateChange: (State) -> Void
    private let queue = DispatchQueue(label: "OneEar.input", qos: .userInteractive)
    private let injector = InputInjector()
    private var listener: NWListener?
    private var session: InputSession?
    private var statusTimer: DispatchSourceTimer?

    init(pairingCode: String, onStateChange: @escaping (State) -> Void) {
        self.pairingCode = pairingCode
        self.onStateChange = onStateChange
        injector.onReturnToPC = { [weak self] height in
            self?.session?.send([MessageType.controlReturned, UInt8(height >> 8), UInt8(height & 0xFF)])
        }
    }

    func start() {
        let tcpOptions = NWProtocolTCP.Options()
        tcpOptions.noDelay = true
        let parameters = NWParameters(tls: nil, tcp: tcpOptions)
        parameters.allowLocalEndpointReuse = true

        do {
            let listener = try NWListener(using: parameters, on: NWEndpoint.Port(rawValue: WireProtocol.port)!)
            listener.newConnectionHandler = { [weak self] connection in
                self?.accept(connection)
            }
            listener.stateUpdateHandler = { [weak self] state in
                if case .failed(let error) = state {
                    self?.onStateChange(.failed(reason: error.localizedDescription))
                }
            }
            listener.start(queue: queue)
            self.listener = listener
        } catch {
            onStateChange(.failed(reason: error.localizedDescription))
        }

        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + 1, repeating: 1)
        timer.setEventHandler { [weak self] in
            self?.checkSession()
        }
        timer.resume()
        statusTimer = timer
    }

    private func accept(_ connection: NWConnection) {
        let newSession = InputSession(connection: connection, pairingCode: pairingCode, queue: queue)

        // The current session is only replaced after the new one proves that it knows the pairing code.
        newSession.onAuthenticated = { [weak self, weak newSession] in
            guard let self, let newSession else {
                return
            }

            self.session?.close()
            self.session = newSession
            InputInjector.requestPermission()
            self.sendStatus()
        }
        newSession.onMessages = { [weak self] messages in
            self?.replay(messages)
        }
        newSession.onClosed = { [weak self, weak newSession] in
            guard let self, let newSession, self.session === newSession else {
                return
            }

            self.session = nil
            self.injector.releaseEverything()
            self.onStateChange(.notShared)
        }
        newSession.start()
    }

    private func checkSession() {
        guard let session else {
            return
        }

        if session.isSilent {
            session.close()
        } else {
            sendStatus()
        }
    }

    private func sendStatus() {
        let isAllowed = InputInjector.hasPermission
        session?.send([MessageType.status, isAllowed ? 1 : 0])
        onStateChange(isAllowed ? .connected : .needsPermission)
    }

    private func replay(_ messages: [UInt8]) {
        var reader = MessageReader(bytes: messages)

        while let type = reader.readByte() {
            switch type {
            case MessageType.enter:
                guard let isMacOnRight = reader.readFlag(), let height = reader.readUInt16() else { return }
                injector.enter(isMacOnRight: isMacOnRight, height: height)
            case MessageType.move:
                guard let horizontal = reader.readInt16(), let vertical = reader.readInt16() else { return }
                injector.move(horizontal: Int(horizontal), vertical: Int(vertical))
            case MessageType.button:
                guard let button = reader.readByte(), let isDown = reader.readFlag() else { return }
                injector.setButton(button, isDown: isDown)
            case MessageType.scroll:
                guard let horizontal = reader.readInt16(), let vertical = reader.readInt16() else { return }
                injector.scroll(horizontal: Int32(horizontal), vertical: Int32(vertical))
            case MessageType.key:
                guard let keyCode = reader.readByte(), let isDown = reader.readFlag(), let isRepeat = reader.readFlag() else { return }
                injector.setKey(UInt16(keyCode), isDown: isDown, isRepeat: isRepeat)
            case MessageType.leave:
                injector.leave()
            case MessageType.heartbeat:
                break
            default:
                return
            }
        }
    }
}

private struct MessageReader {
    let bytes: [UInt8]
    private var position = 0

    init(bytes: [UInt8]) {
        self.bytes = bytes
    }

    mutating func readByte() -> UInt8? {
        guard position < bytes.count else {
            return nil
        }

        defer { position += 1 }
        return bytes[position]
    }

    mutating func readFlag() -> Bool? {
        readByte().map { $0 == 1 }
    }

    mutating func readUInt16() -> UInt16? {
        guard let high = readByte(), let low = readByte() else {
            return nil
        }

        return UInt16(high) << 8 | UInt16(low)
    }

    mutating func readInt16() -> Int16? {
        readUInt16().map { Int16(bitPattern: $0) }
    }
}
