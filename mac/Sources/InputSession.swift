import CryptoKit
import Foundation
import Network

/// One encrypted mouse and keyboard connection from the PC. The message layout is described in windows/InputLink.cs.
/// Everything here runs on the queue given at creation.
final class InputSession {
    private static let handshakeTimeout: TimeInterval = 5
    private static let silenceTimeout: TimeInterval = 3
    private static let largestFrame = 4096
    private static let tagLength = 16

    var onAuthenticated: (() -> Void)?
    var onMessages: (([UInt8]) -> Void)?
    var onClosed: (() -> Void)?

    private let connection: NWConnection
    private let pairingCode: String
    private let queue: DispatchQueue
    private var receiveKey: SymmetricKey?
    private var sendKey: SymmetricKey?
    private var receivedFrameCount: UInt64 = 0
    private var sentFrameCount: UInt64 = 0
    private var lastHeardAt = ProcessInfo.processInfo.systemUptime
    private var isClosed = false

    init(connection: NWConnection, pairingCode: String, queue: DispatchQueue) {
        self.connection = connection
        self.pairingCode = pairingCode
        self.queue = queue
    }

    var isSilent: Bool {
        ProcessInfo.processInfo.systemUptime - lastHeardAt > Self.silenceTimeout
    }

    func start() {
        connection.stateUpdateHandler = { [weak self] state in
            if case .failed = state {
                self?.close()
            }
        }
        connection.start(queue: queue)

        receive(exactly: WireProtocol.clientMessageLength) { bytes in
            self.acceptHello(bytes)
        }

        queue.asyncAfter(deadline: .now() + Self.handshakeTimeout) { [weak self] in
            if let self, self.receivedFrameCount == 0 {
                self.close()
            }
        }
    }

    func send(_ message: [UInt8]) {
        guard let sendKey, !isClosed else {
            return
        }

        sentFrameCount += 1

        guard
            let nonce = try? WireProtocol.buildGCMNonce(counter: sentFrameCount),
            let sealed = try? AES.GCM.seal(Data(message), using: sendKey, nonce: nonce)
        else {
            close()
            return
        }

        let encrypted = sealed.ciphertext + sealed.tag
        let lengthPrefix = withUnsafeBytes(of: UInt16(encrypted.count).bigEndian) { Data($0) }
        connection.send(content: lengthPrefix + encrypted, completion: .contentProcessed { _ in })
    }

    func close() {
        guard !isClosed else {
            return
        }

        isClosed = true
        connection.cancel()
        onClosed?()
        onAuthenticated = nil
        onMessages = nil
        onClosed = nil
    }

    private func acceptHello(_ bytes: [UInt8]) {
        let helloKey = WireProtocol.deriveHelloKey(pairingCode: pairingCode)

        guard
            let hello = WireProtocol.parseClientMessage(bytes, helloKey: helloKey),
            hello.type == WireProtocol.inputHelloType
        else {
            close()
            return
        }

        let serverNonce = WireProtocol.makeNonce()
        receiveKey = WireProtocol.deriveInputKey(
            pairingCode: pairingCode, clientNonce: hello.clientNonce, serverNonce: serverNonce, sender: "input-pc"
        )
        sendKey = WireProtocol.deriveInputKey(
            pairingCode: pairingCode, clientNonce: hello.clientNonce, serverNonce: serverNonce, sender: "input-mac"
        )
        connection.send(content: serverNonce, completion: .contentProcessed { _ in })
        receiveNextFrame()
    }

    private func receiveNextFrame() {
        receive(exactly: 2) { lengthBytes in
            let length = Int(lengthBytes[0]) << 8 | Int(lengthBytes[1])

            guard length > Self.tagLength, length <= Self.largestFrame else {
                self.close()
                return
            }

            self.receive(exactly: length) { encrypted in
                self.openFrame(encrypted)
            }
        }
    }

    private func openFrame(_ encrypted: [UInt8]) {
        let tagStart = encrypted.count - Self.tagLength

        guard
            let receiveKey,
            let nonce = try? WireProtocol.buildGCMNonce(counter: receivedFrameCount + 1),
            let sealed = try? AES.GCM.SealedBox(
                nonce: nonce,
                ciphertext: Data(encrypted[..<tagStart]),
                tag: Data(encrypted[tagStart...])
            ),
            let messages = try? AES.GCM.open(sealed, using: receiveKey)
        else {
            close()
            return
        }

        receivedFrameCount += 1
        lastHeardAt = ProcessInfo.processInfo.systemUptime

        if receivedFrameCount == 1 {
            onAuthenticated?()
        }

        onMessages?([UInt8](messages))
        receiveNextFrame()
    }

    private func receive(exactly byteCount: Int, then handle: @escaping ([UInt8]) -> Void) {
        guard !isClosed else {
            return
        }

        connection.receive(minimumIncompleteLength: byteCount, maximumLength: byteCount) { data, _, _, _ in
            guard let data, data.count == byteCount else {
                self.close()
                return
            }

            handle([UInt8](data))
        }
    }
}
