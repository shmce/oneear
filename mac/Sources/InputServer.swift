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
        static let textFromPC: UInt8 = 17
        static let clipboardSharingOn: UInt8 = 18
        static let status: UInt8 = 20
        static let controlReturned: UInt8 = 21
        static let textFromMac: UInt8 = 22
    }

    private static let maximumTextBytes = 1_000_000
    private static let textPartBytes = 2048

    private let pairingCode: String
    private let onStateChange: (State) -> Void
    private let queue = DispatchQueue(label: "OneEar.input", qos: .userInteractive)
    private let injector = InputInjector()
    private let clipboard = ClipboardSync()
    private var listener: NWListener?
    private var session: InputSession?
    private var statusTimer: DispatchSourceTimer?
    private var isClipboardShared = false
    private var incomingText: [UInt8] = []

    init(pairingCode: String, onStateChange: @escaping (State) -> Void) {
        self.pairingCode = pairingCode
        self.onStateChange = onStateChange
        injector.onReturnToPC = { [weak self] height in
            self?.session?.send([MessageType.controlReturned, UInt8(height >> 8), UInt8(height & 0xFF)])
            self?.sendCopiedText()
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
            self.isClipboardShared = false
            self.incomingText = []
            self.clipboard.ignoreCurrentContent()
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
                sendCopiedText()
            case MessageType.heartbeat:
                break
            case MessageType.clipboardSharingOn:
                isClipboardShared = true
            case MessageType.textFromPC:
                guard
                    let isLastPart = reader.readFlag(),
                    let length = reader.readUInt16(),
                    let part = reader.readBytes(Int(length))
                else { return }
                collectText(part, isLastPart: isLastPart)
            default:
                return
            }
        }
    }

    // MARK: - Copied text

    private func collectText(_ part: [UInt8], isLastPart: Bool) {
        guard incomingText.count + part.count <= Self.maximumTextBytes else {
            session?.close()
            return
        }

        incomingText += part

        if isLastPart {
            clipboard.write(String(decoding: incomingText, as: UTF8.self))
            incomingText = []
        }
    }

    private func sendCopiedText() {
        guard isClipboardShared, let currentSession = session else {
            return
        }

        clipboard.readNewText { [queue] text in
            queue.async {
                Self.send(text, through: currentSession)
            }
        }
    }

    /// Splits text into parts: type | is last part | UTF-8 bytes.
    private static func send(_ text: String, through session: InputSession) {
        let bytes = Array(text.utf8)

        guard bytes.count <= maximumTextBytes else {
            return
        }

        for start in stride(from: 0, to: bytes.count, by: textPartBytes) {
            let end = min(start + textPartBytes, bytes.count)
            let isLastPart: UInt8 = end == bytes.count ? 1 : 0
            session.send([MessageType.textFromMac, isLastPart] + bytes[start..<end])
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

    mutating func readBytes(_ count: Int) -> [UInt8]? {
        guard position + count <= bytes.count else {
            return nil
        }

        defer { position += count }
        return Array(bytes[position..<(position + count)])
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
