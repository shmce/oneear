import CoreAudio
import CryptoKit
import Foundation

/// Waits for the paired PC to say hello, then streams the Mac's sound to it until it leaves.
final class AudioServer {
    enum State {
        case waiting
        case streaming(address: String)
        case failed(reason: String)
    }

    private struct Client {
        let address: sockaddr_in
        let clientNonce: Data
        let serverNonce: Data
        let audioKey: SymmetricKey
        var counter: UInt64 = 0
        var lastHeardAt: TimeInterval
    }

    private static let clientTimeout: TimeInterval = 5

    private let pairingCode: String
    private let helloKey: SymmetricKey
    private let onStateChange: (State) -> Void
    private let queue = DispatchQueue(label: "OneEar.server", qos: .userInteractive)
    private let capture = SystemAudioCapture()
    private var socketDescriptor: Int32 = -1
    private var readSource: DispatchSourceRead?
    private var maintenanceTimer: DispatchSourceTimer?
    private var client: Client?
    private var pendingSamples = Data()

    init(pairingCode: String, onStateChange: @escaping (State) -> Void) {
        self.pairingCode = pairingCode
        self.onStateChange = onStateChange
        helloKey = WireProtocol.deriveHelloKey(pairingCode: pairingCode)
    }

    func start() {
        queue.async { [self] in
            guard openSocket() else {
                onStateChange(.failed(reason: "Could not open the network port: \(String(cString: strerror(errno)))"))
                return
            }

            startReading()
            startMaintenanceTimer()
            restartCaptureWhenOutputDeviceChanges()
            onStateChange(.waiting)
        }
    }

    // MARK: - Network

    private func openSocket() -> Bool {
        socketDescriptor = socket(AF_INET, SOCK_DGRAM, 0)

        guard socketDescriptor >= 0, fcntl(socketDescriptor, F_SETFL, O_NONBLOCK) == 0 else {
            return false
        }

        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = WireProtocol.port.bigEndian
        address.sin_addr.s_addr = INADDR_ANY

        let result = withUnsafePointer(to: &address) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(socketDescriptor, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        return result == 0
    }

    private func startReading() {
        let source = DispatchSource.makeReadSource(fileDescriptor: socketDescriptor, queue: queue)
        source.setEventHandler { [weak self] in
            self?.readMessages()
        }
        source.resume()
        readSource = source
    }

    private func readMessages() {
        var buffer = [UInt8](repeating: 0, count: 2048)

        while true {
            var sender = sockaddr_in()
            var senderLength = socklen_t(MemoryLayout<sockaddr_in>.size)
            let length = withUnsafeMutablePointer(to: &sender) { pointer in
                pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    recvfrom(socketDescriptor, &buffer, buffer.count, 0, $0, &senderLength)
                }
            }

            guard length >= 0 else {
                return
            }

            if let message = WireProtocol.parseClientMessage(Array(buffer[0..<length]), helloKey: helloKey) {
                handle(message, from: sender)
            }
        }
    }

    private func handle(_ message: WireProtocol.ClientMessage, from sender: sockaddr_in) {
        let isCurrentClient = client?.clientNonce == message.clientNonce

        switch message.type {
        case WireProtocol.goodbyeType where isCurrentClient:
            disconnect()
        case WireProtocol.helloType where isCurrentClient:
            client?.lastHeardAt = ProcessInfo.processInfo.systemUptime
            sendKeepAlive()
        case WireProtocol.helloType where client == nil:
            connect(clientNonce: message.clientNonce, address: sender)
        default:
            break
        }
    }

    private func send(_ samples: Data) -> Bool {
        guard var currentClient = client else {
            return false
        }

        currentClient.counter += 1
        client = currentClient

        guard let packet = try? WireProtocol.buildAudioPacket(
            samples: samples,
            serverNonce: currentClient.serverNonce,
            counter: currentClient.counter,
            key: currentClient.audioKey
        ) else {
            return false
        }

        var address = currentClient.address
        let sentLength = packet.withUnsafeBytes { bytes in
            withUnsafePointer(to: &address) { pointer in
                pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    sendto(socketDescriptor, bytes.baseAddress, bytes.count, 0, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
        }
        return sentLength == packet.count
    }

    private func sendKeepAlive() {
        if !send(Data()) {
            onStateChange(.failed(reason: "Could not reach the PC. Check Local Network in Privacy & Security."))
        }
    }

    // MARK: - Connection

    private func connect(clientNonce: Data, address: sockaddr_in) {
        let serverNonce = Data((0..<WireProtocol.nonceLength).map { _ in UInt8.random(in: .min ... .max) })
        client = Client(
            address: address,
            clientNonce: clientNonce,
            serverNonce: serverNonce,
            audioKey: WireProtocol.deriveAudioKey(pairingCode: pairingCode, clientNonce: clientNonce, serverNonce: serverNonce),
            lastHeardAt: ProcessInfo.processInfo.systemUptime
        )
        sendKeepAlive()
        startCapture()
    }

    private func disconnect() {
        client = nil
        capture.stop()
        onStateChange(.waiting)
    }

    private func startMaintenanceTimer() {
        let timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + 1, repeating: 1)
        timer.setEventHandler { [weak self] in
            self?.performMaintenance()
        }
        timer.resume()
        maintenanceTimer = timer
    }

    private func performMaintenance() {
        guard let client else {
            return
        }

        if ProcessInfo.processInfo.systemUptime - client.lastHeardAt > Self.clientTimeout {
            disconnect()
        } else if !capture.isRunning {
            startCapture()
        }
    }

    // MARK: - Sound

    private func startCapture() {
        guard let client else {
            return
        }

        pendingSamples.removeAll()

        do {
            try capture.start { [weak self] samples in
                self?.queue.async {
                    self?.sendInPackets(samples)
                }
            }
            onStateChange(.streaming(address: String(cString: inet_ntoa(client.address.sin_addr))))
        } catch {
            onStateChange(.failed(reason: error.localizedDescription))
        }
    }

    private func sendInPackets(_ samples: Data) {
        pendingSamples.append(samples)

        while pendingSamples.count >= WireProtocol.bytesPerPacket {
            _ = send(Data(pendingSamples.prefix(WireProtocol.bytesPerPacket)))
            pendingSamples.removeFirst(WireProtocol.bytesPerPacket)
        }
    }

    private func restartCaptureWhenOutputDeviceChanges() {
        var address = AudioObjectPropertyAddress(
            mSelector: kAudioHardwarePropertyDefaultOutputDevice,
            mScope: kAudioObjectPropertyScopeGlobal,
            mElement: kAudioObjectPropertyElementMain
        )
        AudioObjectAddPropertyListenerBlock(AudioObjectID(kAudioObjectSystemObject), &address, queue) { [weak self] _, _ in
            guard let self, self.client != nil else {
                return
            }

            self.capture.stop()
            self.startCapture()
        }
    }
}
