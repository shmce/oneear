import Foundation

/// A random code created on first launch. The PC needs it to connect and to decrypt the sound.
enum PairingCode {
    private static let storageKey = "pairingCode"
    private static let length = 16

    // Leaves out I, O, 0 and 1 because they are easy to misread.
    private static let alphabet = Array("ABCDEFGHJKLMNPQRSTUVWXYZ23456789")

    static func loadOrCreate() -> String {
        if let savedCode = UserDefaults.standard.string(forKey: storageKey) {
            return savedCode
        }

        let newCode = String((0..<length).map { _ in alphabet.randomElement()! })
        UserDefaults.standard.set(newCode, forKey: storageKey)
        return newCode
    }

    /// Adds a dash after every four characters, such as ABCD-EFGH-JKLM-NPQR.
    static func formatForDisplay(_ code: String) -> String {
        let characters = Array(code)
        return stride(from: 0, to: characters.count, by: 4)
            .map { String(characters[$0..<min($0 + 4, characters.count)]) }
            .joined(separator: "-")
    }
}
