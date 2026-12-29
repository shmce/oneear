import AppKit
import ApplicationServices
import IOKit.pwr_mgt

/// Moves this Mac's pointer and presses its keys and buttons on behalf of the PC.
final class InputInjector {
    private struct Click {
        let button: UInt8
        let time: TimeInterval
        let position: CGPoint
        let count: Int64
    }

    private static let capsLockKey: CGKeyCode = 57
    private static let modifierKeys: [CGKeyCode: CGEventFlags] = [
        54: .maskCommand, 55: .maskCommand,
        56: .maskShift, 60: .maskShift,
        58: .maskAlternate, 61: .maskAlternate,
        59: .maskControl, 62: .maskControl
    ]
    private static let doubleClickDistance: CGFloat = 5
    private static let idleTimeBeforeResync: TimeInterval = 0.5
    private static let wheelUnitsPerNotch: Int32 = 120
    private static let pixelsPerNotch: Int32 = 60

    /// Called with a height from 0 (top) to 65535 (bottom) when the pointer is pushed back toward the PC.
    var onReturnToPC: ((UInt16) -> Void)?

    private let eventSource = CGEventSource(stateID: .hidSystemState)
    private var displays: [CGRect] = []
    private var position = CGPoint.zero
    private var lastMoveAt: TimeInterval = 0
    private var isActive = false
    private var isMacOnRight = true
    private var isCapsLockOn = false
    private var pressedKeys: Set<CGKeyCode> = []
    private var pressedButtons: Set<UInt8> = []
    private var lastClick: Click?

    static var hasPermission: Bool {
        AXIsProcessTrusted()
    }

    /// Shows the macOS permission window when Accessibility access is missing.
    static func requestPermission() {
        let promptOption = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        _ = AXIsProcessTrustedWithOptions([promptOption: true] as CFDictionary)
    }

    func enter(isMacOnRight: Bool, height: UInt16) {
        displays = Self.findDisplays()

        guard !displays.isEmpty else {
            onReturnToPC?(height)
            return
        }

        self.isMacOnRight = isMacOnRight
        isActive = true
        wakeDisplay()

        let desktop = desktopBounds
        let column = isMacOnRight ? desktop.minX + 1 : desktop.maxX - 2
        let row = desktop.minY + CGFloat(height) / CGFloat(UInt16.max) * (desktop.height - 1)
        movePointer(to: CGPoint(x: column, y: row), horizontal: 0, vertical: 0)
    }

    func leave() {
        isActive = false
    }

    func move(horizontal: Int, vertical: Int) {
        guard isActive else {
            return
        }

        followOtherPointerMovement()
        let target = CGPoint(x: position.x + CGFloat(horizontal), y: position.y + CGFloat(vertical))
        let desktop = desktopBounds
        let isPastEdge = isMacOnRight ? target.x < desktop.minX : target.x >= desktop.maxX

        if isPastEdge && pressedButtons.isEmpty {
            isActive = false
            let relativeHeight = (target.y - desktop.minY) / (desktop.height - 1)
            onReturnToPC?(UInt16(min(max(relativeHeight, 0), 1) * CGFloat(UInt16.max)))
            return
        }

        movePointer(to: target, horizontal: horizontal, vertical: vertical)
    }

    func setButton(_ button: UInt8, isDown: Bool) {
        if isDown {
            pressedButtons.insert(button)
            countClick(button)
        } else if pressedButtons.remove(button) == nil {
            return
        }

        let event = makeMouseEvent(Self.buttonEventType(button, isDown: isDown), button: button)
        event?.setIntegerValueField(.mouseEventClickState, value: lastClick?.count ?? 1)
        event?.post(tap: .cghidEventTap)
    }

    func scroll(horizontal: Int32, vertical: Int32) {
        // Windows counts right as positive and macOS counts left as positive.
        let event = CGEvent(
            scrollWheelEvent2Source: eventSource,
            units: .pixel,
            wheelCount: 2,
            wheel1: vertical * Self.pixelsPerNotch / Self.wheelUnitsPerNotch,
            wheel2: -horizontal * Self.pixelsPerNotch / Self.wheelUnitsPerNotch,
            wheel3: 0
        )
        event?.flags = modifierFlags
        event?.post(tap: .cghidEventTap)
    }

    func setKey(_ keyCode: CGKeyCode, isDown: Bool, isRepeat: Bool) {
        if keyCode == Self.capsLockKey {
            if isDown && !isRepeat {
                isCapsLockOn.toggle()
            }
            return
        }

        if isDown {
            pressedKeys.insert(keyCode)
        } else if pressedKeys.remove(keyCode) == nil {
            return
        }

        guard let event = CGEvent(keyboardEventSource: eventSource, virtualKey: keyCode, keyDown: isDown) else {
            return
        }

        // macOS marks arrow, function and number pad keys by itself, and shortcuts rely on those marks.
        let keyCategory = event.flags.intersection([.maskSecondaryFn, .maskNumericPad])
        event.flags = keyCategory.union(modifierFlags)
        event.setIntegerValueField(.keyboardEventAutorepeat, value: isRepeat ? 1 : 0)
        event.post(tap: .cghidEventTap)
    }

    /// Lets go of everything the PC was holding, so nothing stays stuck after a lost connection.
    func releaseEverything() {
        for button in pressedButtons {
            setButton(button, isDown: false)
        }

        for keyCode in pressedKeys {
            setKey(keyCode, isDown: false, isRepeat: false)
        }

        isActive = false
    }

    private var desktopBounds: CGRect {
        displays.reduce(CGRect.null) { $0.union($1) }
    }

    private var modifierFlags: CGEventFlags {
        let initialFlags: CGEventFlags = isCapsLockOn ? .maskAlphaShift : []
        return pressedKeys.reduce(initialFlags) { $0.union(Self.modifierKeys[$1] ?? []) }
    }

    private static func findDisplays() -> [CGRect] {
        var displayIDs = [CGDirectDisplayID](repeating: 0, count: 16)
        var displayCount: UInt32 = 0

        guard CGGetActiveDisplayList(UInt32(displayIDs.count), &displayIDs, &displayCount) == .success else {
            return []
        }

        return displayIDs.prefix(Int(displayCount)).map { CGDisplayBounds($0) }
    }

    private func wakeDisplay() {
        var assertionID = IOPMAssertionID(0)
        IOPMAssertionDeclareUserActivity("OneEar" as CFString, kIOPMUserActiveLocal, &assertionID)
    }

    /// The Mac's own trackpad may have moved the pointer since the PC last did.
    private func followOtherPointerMovement() {
        let isIdle = ProcessInfo.processInfo.systemUptime - lastMoveAt > Self.idleTimeBeforeResync

        if isIdle, let actualPosition = CGEvent(source: nil)?.location {
            position = actualPosition
        }
    }

    private func movePointer(to target: CGPoint, horizontal: Int, vertical: Int) {
        position = nearestVisiblePoint(to: target)
        lastMoveAt = ProcessInfo.processInfo.systemUptime

        let heldButton = pressedButtons.min()
        let event = makeMouseEvent(Self.moveEventType(heldButton: heldButton), button: heldButton ?? 0)
        event?.setIntegerValueField(.mouseEventDeltaX, value: Int64(horizontal))
        event?.setIntegerValueField(.mouseEventDeltaY, value: Int64(vertical))
        event?.post(tap: .cghidEventTap)
    }

    private func nearestVisiblePoint(to target: CGPoint) -> CGPoint {
        let candidates = displays.map { display in
            CGPoint(
                x: min(max(target.x, display.minX), display.maxX - 1),
                y: min(max(target.y, display.minY), display.maxY - 1)
            )
        }
        return candidates.min { Self.distance($0, target) < Self.distance($1, target) } ?? position
    }

    private func countClick(_ button: UInt8) {
        let now = ProcessInfo.processInfo.systemUptime
        var count: Int64 = 1

        if let lastClick,
           lastClick.button == button,
           now - lastClick.time < NSEvent.doubleClickInterval,
           Self.distance(lastClick.position, position) < Self.doubleClickDistance {
            count = lastClick.count + 1
        }

        lastClick = Click(button: button, time: now, position: position, count: count)
    }

    private func makeMouseEvent(_ type: CGEventType, button: UInt8) -> CGEvent? {
        let eventButton: CGMouseButton

        switch button {
        case 0: eventButton = .left
        case 1: eventButton = .right
        default: eventButton = .center
        }

        let event = CGEvent(
            mouseEventSource: eventSource,
            mouseType: type,
            mouseCursorPosition: position,
            mouseButton: eventButton
        )
        event?.setIntegerValueField(.mouseEventButtonNumber, value: Int64(button))
        event?.flags = modifierFlags
        return event
    }

    private static func buttonEventType(_ button: UInt8, isDown: Bool) -> CGEventType {
        switch button {
        case 0: return isDown ? .leftMouseDown : .leftMouseUp
        case 1: return isDown ? .rightMouseDown : .rightMouseUp
        default: return isDown ? .otherMouseDown : .otherMouseUp
        }
    }

    private static func moveEventType(heldButton: UInt8?) -> CGEventType {
        switch heldButton {
        case nil: return .mouseMoved
        case 0: return .leftMouseDragged
        case 1: return .rightMouseDragged
        default: return .otherMouseDragged
        }
    }

    private static func distance(_ first: CGPoint, _ second: CGPoint) -> CGFloat {
        hypot(first.x - second.x, first.y - second.y)
    }
}
