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
case "click":
    for type in [CGEventType.mouseMoved, .leftMouseDown, .leftMouseUp] {
        mouse(type, Double(args[2])!, Double(args[3])!)
    }
case "escape", "return":
    for down in [true, false] {
        let code: CGKeyCode = args[1] == "return" ? 36 : 53
        let event = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: down)
        event?.post(tap: .cghidEventTap)
        Thread.sleep(forTimeInterval: 0.05)
    }
case "next-item", "previous-item":
    for key: CGKeyCode in [args[1] == "next-item" ? 125 : 126, 36] {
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
case "drag-up":
    let x = Double(args[2])!, y = Double(args[3])!, end = Double(args[4])!
    mouse(.mouseMoved, x, y)
    mouse(.leftMouseDown, x, y)
    for n in 1...12 { mouse(.leftMouseDragged, x, y + (end - y) * Double(n) / 12) }
    mouse(.leftMouseUp, x, end)
default:
    exit(2)
}
