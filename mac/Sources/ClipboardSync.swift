import AppKit

/// Reads and writes copied text on this Mac. All clipboard access happens on the main thread.
final class ClipboardSync {
    // Password managers use these marks to keep copied content on this Mac.
    private static let privateTypes: [NSPasteboard.PasteboardType] = [
        NSPasteboard.PasteboardType("org.nspasteboard.ConcealedType"),
        NSPasteboard.PasteboardType("org.nspasteboard.TransientType")
    ]

    private var lastSeenChange = 0

    /// Treats whatever is copied right now as old, so only later copies are shared.
    func ignoreCurrentContent() {
        DispatchQueue.main.async { [self] in
            lastSeenChange = NSPasteboard.general.changeCount
        }
    }

    func write(_ text: String) {
        DispatchQueue.main.async { [self] in
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(text, forType: .string)
            lastSeenChange = NSPasteboard.general.changeCount
        }
    }

    /// Calls handle only when new text was copied. macOS may ask the user for permission first.
    func readNewText(then handle: @escaping (String) -> Void) {
        DispatchQueue.main.async { [self] in
            let pasteboard = NSPasteboard.general

            guard pasteboard.changeCount != lastSeenChange else {
                return
            }

            lastSeenChange = pasteboard.changeCount
            let types = pasteboard.types ?? []
            let isPrivate = types.contains { Self.privateTypes.contains($0) }

            if types.contains(.string), !isPrivate, let text = pasteboard.string(forType: .string) {
                handle(text)
            }
        }
    }
}
