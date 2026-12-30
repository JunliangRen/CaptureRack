import AppKit
import Vision

// Screen coordinates from Vision are converted to the same logical points as CGEvent.
let args = CommandLine.arguments
let screen = CGDisplayBounds(CGMainDisplayID())
let source = CGEventSource(stateID: .hidSystemState)

func mouse(_ kind: CGEventType, _ x: Double, _ y: Double) {
    CGEvent(mouseEventSource: source, mouseType: kind, mouseCursorPosition: CGPoint(x: x, y: y), mouseButton: .left)?
        .post(tap: .cghidEventTap)
    Thread.sleep(forTimeInterval: 0.04)
}

switch args[1] {
case "screen":
    print("\(screen.width) \(screen.height)")
case "window":
    let pid = Int32(args[2])!
    let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID)
        as? [[String: Any]] ?? []
    guard let window = windows.first(where: {
        $0[kCGWindowOwnerPID as String] as? Int32 == pid && $0[kCGWindowLayer as String] as? Int == 0
    }), let bounds = window[kCGWindowBounds as String] else { exit(1) }
    print(String(decoding: try JSONSerialization.data(withJSONObject: bounds), as: UTF8.self))
case "front":
    NSRunningApplication(processIdentifier: Int32(args[2])!)?.activate(options: [.activateAllWindows])
case "frontmost":
    print(NSWorkspace.shared.frontmostApplication?.processIdentifier ?? -1)
case "ocr":
    let request = VNRecognizeTextRequest()
    request.recognitionLevel = .accurate
    request.customWords = ["CaptureRack", "Frame", "waveform", "PCM", "dBFS"]
    try VNImageRequestHandler(url: URL(fileURLWithPath: args[2])).perform([request])
    let items: [[String: Any]] = (request.results ?? []).compactMap {
        guard let text = $0.topCandidates(1).first?.string else { return nil }
        let box = $0.boundingBox
        return ["text": text, "left": box.minX * screen.width, "y": (1 - box.midY) * screen.height,
                "width": box.width * screen.width]
    }
    print(String(decoding: try JSONSerialization.data(withJSONObject: items), as: UTF8.self))
case "hover":
    mouse(.mouseMoved, Double(args[2])!, Double(args[3])!)
case "click":
    for type in [CGEventType.mouseMoved, .leftMouseDown, .leftMouseUp] {
        mouse(type, Double(args[2])!, Double(args[3])!)
    }
case "scroll":
    mouse(.mouseMoved, Double(args[2])!, Double(args[3])!)
    let scroll = CGEvent(scrollWheelEvent2Source: source, units: .pixel, wheelCount: 1,
                         wheel1: Int32(args[4])!, wheel2: 0, wheel3: 0)
    scroll?.post(tap: .cghidEventTap)
    Thread.sleep(forTimeInterval: 0.2)
case "double-click":
    let point = CGPoint(x: Double(args[2])!, y: Double(args[3])!)
    for count in 1...2 {
        for type in [CGEventType.leftMouseDown, .leftMouseUp] {
            let event = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: point, mouseButton: .left)
            event?.setIntegerValueField(.mouseEventClickState, value: Int64(count))
            event?.post(tap: .cghidEventTap)
            Thread.sleep(forTimeInterval: 0.035)
        }
    }
case "escape", "return", "settings-back":
    for down in [true, false] {
        let code: CGKeyCode = args[1] == "return" ? 36 : args[1] == "settings-back" ? 123 : 53
        let event = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: down)
        if args[1] == "settings-back" { event?.flags = .maskAlternate }
        event?.post(tap: .cghidEventTap)
        Thread.sleep(forTimeInterval: 0.05)
    }
case "select-item":
    let index = Int(args[2])!
    for key: CGKeyCode in Array(repeating: 126, count: 4) + Array(repeating: 125, count: index) + [36] {
        for down in [true, false] {
            CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: down)?.post(tap: .cghidEventTap)
            Thread.sleep(forTimeInterval: 0.05)
        }
    }
case "paste-path":
    NSPasteboard.general.clearContents()
    NSPasteboard.general.setString(args[2], forType: .string)
    for code: CGKeyCode in [0, 9] { // Command+A, Command+V in the focused output folder field.
        for down in [true, false] {
            let key = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: down)
            key?.flags = .maskCommand
            key?.post(tap: .cghidEventTap)
            Thread.sleep(forTimeInterval: 0.05)
        }
    }
case "fit-window":
    let app = AXUIElementCreateApplication(Int32(args[2])!)
    var value: CFTypeRef?
    let result = AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &value)
    guard result == .success, let windows = value as? [AXUIElement], let window = windows.first else {
        fputs("Cannot inspect app windows: \(result.rawValue)\n", stderr)
        exit(1)
    }
    var origin = CGPoint(x: 2, y: 28)
    var size = CGSize(width: screen.width - 4, height: screen.height - 60)
    let moved = AXUIElementSetAttributeValue(window, kAXPositionAttribute as CFString, AXValueCreate(.cgPoint, &origin)!)
    let resized = AXUIElementSetAttributeValue(window, kAXSizeAttribute as CFString, AXValueCreate(.cgSize, &size)!)
    guard moved == .success && resized == .success else {
        fputs("Cannot fit app window: \(moved.rawValue), \(resized.rawValue)\n", stderr)
        exit(1)
    }
default:
    exit(2)
}
