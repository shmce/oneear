import AppKit
import ServiceManagement
import SwiftUI

@main
struct OneEarApp: App {
    @StateObject private var model = AppModel()

    var body: some Scene {
        MenuBarExtra("OneEar", systemImage: model.isStreaming ? "headphones.circle.fill" : "headphones") {
            Text(model.status)
            Text(model.inputStatus)
            if model.needsInputPermission {
                Button("Open Accessibility Settings") {
                    NSWorkspace.shared.open(AppModel.accessibilitySettingsURL)
                }
            }
            Divider()
            Text("Pairing code: \(model.displayedPairingCode)")
            Button("Copy Pairing Code") {
                NSPasteboard.general.clearContents()
                NSPasteboard.general.setString(model.displayedPairingCode, forType: .string)
            }
            Divider()
            Toggle("Open at Login", isOn: Binding(get: { model.opensAtLogin }, set: { model.setOpensAtLogin($0) }))
            Button("Quit OneEar") {
                NSApplication.shared.terminate(nil)
            }
        }
    }
}

final class AppModel: ObservableObject {
    static let accessibilitySettingsURL = URL(
        string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility"
    )!

    @Published private(set) var status = "Starting"
    @Published private(set) var isStreaming = false
    @Published private(set) var inputStatus = "Mouse and keyboard are not shared"
    @Published private(set) var needsInputPermission = false
    @Published private(set) var opensAtLogin = SMAppService.mainApp.status == .enabled

    let displayedPairingCode: String
    private var server: AudioServer?
    private var inputServer: InputServer?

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

        let inputServer = InputServer(pairingCode: pairingCode) { [weak self] state in
            DispatchQueue.main.async {
                self?.show(state)
            }
        }
        self.inputServer = inputServer
        inputServer.start()
    }

    func setOpensAtLogin(_ isEnabled: Bool) {
        do {
            if isEnabled {
                try SMAppService.mainApp.register()
            } else {
                try SMAppService.mainApp.unregister()
            }
        } catch {
            NSAlert(error: error).runModal()
        }

        opensAtLogin = SMAppService.mainApp.status == .enabled
    }

    private func show(_ state: InputServer.State) {
        needsInputPermission = false

        switch state {
        case .notShared:
            inputStatus = "Mouse and keyboard are not shared"
        case .needsPermission:
            inputStatus = "Mouse and keyboard need Accessibility access"
            needsInputPermission = true
        case .connected:
            inputStatus = "Mouse and keyboard are shared"
        case .failed(let reason):
            inputStatus = "Mouse and keyboard sharing failed: \(reason)"
        }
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
