import AppKit
import SwiftUI

@main
struct OneEarApp: App {
    @StateObject private var model = AppModel()

    var body: some Scene {
        MenuBarExtra("OneEar", systemImage: model.isStreaming ? "headphones.circle.fill" : "headphones") {
            Text(model.status)
            Divider()
            Text("Pairing code: \(model.displayedPairingCode)")
            Button("Copy Pairing Code") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(model.displayedPairingCode, forType: .string)
            }
            Divider()
            Button("Quit OneEar") {
                NSApplication.shared.terminate(nil)
            }
        }
    }
}

final class AppModel: ObservableObject {
    @Published private(set) var status = "Starting"
    @Published private(set) var isStreaming = false

    let displayedPairingCode: String
    private var server: AudioServer?

    init() {
        let pairingCode = PairingCode.loadOrCreate()
        displayedPairingCode = PairingCode.formatForDisplay(pairingCode)

        let server = AudioServer(pairingCode: pairingCode) { [weak self] state in
            DispatchQueue.main.async {
                self?.show(state)
            }
        }
        self.server = server
        server.start()
    }

    private func show(_ state: AudioServer.State) {
        switch state {
        case .waiting:
            status = "Waiting for the PC"
            isStreaming = false
        case .streaming(let address):
            status = "Playing on the PC at \(address)"
            isStreaming = true
        case .failed(let reason):
            status = reason
            isStreaming = false
        }
    }
}
