import CryptoKit
import Foundation

/// The message format shared with the PC app. The full layout is described in windows/Protocol.cs.
enum WireProtocol {
    static let port: UInt16 = 24810
    static let sampleRate = 48_000.0
    static let bytesPerPacket = 960 // 5 milliseconds of 48 kHz stereo 16-bit sound
    static let nonceLength = 16

    static let helloType: UInt8 = 1
    static let audioType: UInt8 = 2
    static let goodbyeType: UInt8 = 3
    static let inputHelloType: UInt8 = 4
    static let clientMessageLength = 53

    private static let magic = Array("1EAR".utf8)
    private static let signedLength = 21

    struct ClientMessage {
        let type: UInt8
        let clientNonce: Data
    }

    static func deriveHelloKey(pairingCode: String) -> SymmetricKey {
        deriveKey(pairingCode: pairingCode, salt: Data("oneear".utf8), info: "hello")
    }

    static func deriveAudioKey(pairingCode: String, clientNonce: Data, serverNonce: Data) -> SymmetricKey {
        deriveKey(pairingCode: pairingCode, salt: clientNonce + serverNonce, info: "audio")
    }

    /// Each direction has its own key, named "input-pc" or "input-mac" after the sender.
    static func deriveInputKey(pairingCode: String, clientNonce: Data, serverNonce: Data, sender: String) -> SymmetricKey {
        deriveKey(pairingCode: pairingCode, salt: clientNonce + serverNonce, info: sender)
    }

    static func makeNonce() -> Data {
        Data((0..<nonceLength).map { _ in UInt8.random(in: .min ... .max) })
    }

    static func buildGCMNonce(counter: UInt64) throws -> AES.GCM.Nonce {
        try AES.GCM.Nonce(data: Data(count: 4) + bigEndianBytes(counter))
    }

    /// Returns nil unless the message was made by a PC that knows the pairing code.
    static func parseClientMessage(_ bytes: [UInt8], helloKey: SymmetricKey) -> ClientMessage? {
        guard bytes.count == clientMessageLength, Array(bytes[0..<4]) == magic else {
            return nil
        }

        let signedPart = Data(bytes[0..<signedLength])
        let signature = Data(bytes[signedLength...])

        guard HMAC<SHA256>.isValidAuthenticationCode(signature, authenticating: signedPart, using: helloKey) else {
            return nil
        }

        return ClientMessage(type: bytes[4], clientNonce: Data(bytes[5..<signedLength]))
    }

    static func buildAudioPacket(samples: Data, serverNonce: Data, counter: UInt64, key: SymmetricKey) throws -> Data {
        let header = Data(magic) + Data([audioType]) + serverNonce + bigEndianBytes(counter)
        let gcmNonce = try buildGCMNonce(counter: counter)
        let sealed = try AES.GCM.seal(samples, using: key, nonce: gcmNonce, authenticating: header)
        return header + sealed.ciphertext + sealed.tag
    }

    private static func bigEndianBytes(_ value: UInt64) -> Data {
        withUnsafeBytes(of: value.bigEndian) { Data($0) }
    }

    private static func deriveKey(pairingCode: String, salt: Data, info: String) -> SymmetricKey {
        HKDF<SHA256>.deriveKey(
            inputKeyMaterial: SymmetricKey(data: Data(pairingCode.utf8)),
            salt: salt,
            info: Data(info.utf8),
            outputByteCount: 32
        )
    }
}
