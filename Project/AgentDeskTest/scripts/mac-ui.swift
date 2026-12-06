// mac-ui.swift — the macOS side of the sample scripts: find a UI element by its accessibility name, then
// click / right-click / drag with the real mouse. Needs Accessibility permission for the terminal running
// it (System Settings → Privacy & Security → Accessibility).
//
//   swift scripts/mac-ui.swift trusted
//   swift scripts/mac-ui.swift find  <app name or pid> <element name>      → "x y w h" (screen points), top-most match
//   swift scripts/mac-ui.swift click <x> <y> [right]
//   swift scripts/mac-ui.swift drag  <x1> <y1> <x2> <y2> [steps]
//   swift scripts/mac-ui.swift dump  <app name or pid> [depth]             → the tree (role · name · frame)
import AppKit
import ApplicationServices

func fail(_ m: String) -> Never { FileHandle.standardError.write((m + "\n").data(using: .utf8)!); exit(1) }

func app(_ key: String) -> AXUIElement {
    if let pid = Int32(key) { return AXUIElementCreateApplication(pid) }
    guard let a = NSWorkspace.shared.runningApplications.first(where: {
        $0.localizedName == key || $0.bundleIdentifier == key || $0.executableURL?.lastPathComponent == key })
    else { fail("no running app '\(key)'") }
    return AXUIElementCreateApplication(a.processIdentifier)
}

func attr<T>(_ e: AXUIElement, _ name: String) -> T? {
    var v: CFTypeRef?
    guard AXUIElementCopyAttributeValue(e, name as CFString, &v) == .success else { return nil }
    return v as? T
}

func frame(_ e: AXUIElement) -> CGRect? {
    guard let p: AXValue = attr(e, kAXPositionAttribute), let s: AXValue = attr(e, kAXSizeAttribute) else { return nil }
    var pt = CGPoint.zero, sz = CGSize.zero
    AXValueGetValue(p, .cgPoint, &pt); AXValueGetValue(s, .cgSize, &sz)
    return CGRect(origin: pt, size: sz)
}

func names(_ e: AXUIElement) -> [String] {
    [kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute, kAXIdentifierAttribute]
        .compactMap { attr(e, $0) as String? }.filter { !$0.isEmpty }
}

func walk(_ e: AXUIElement, _ depth: Int = 0, _ max: Int = 40, _ visit: (AXUIElement, Int) -> Void) {
    visit(e, depth)
    guard depth < max, let kids: [AXUIElement] = attr(e, kAXChildrenAttribute) else { return }
    for k in kids { walk(k, depth + 1, max, visit) }
}

func post(_ type: CGEventType, _ p: CGPoint, _ button: CGMouseButton = .left) {
    CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: p, mouseButton: button)?.post(tap: .cghidEventTap)
}

let a = CommandLine.arguments
guard a.count >= 2 else { fail("usage: mac-ui.swift trusted | find | click | drag | dump") }
switch a[1] {
case "trusted":
    print(AXIsProcessTrusted() ? "yes" : "no — grant Accessibility to the terminal running this")
case "find":
    guard a.count >= 4 else { fail("find <app> <name>") }
    var best: CGRect?
    walk(app(a[2])) { e, _ in
        guard names(e).contains(a[3]), let f = frame(e), f.width > 0 else { return }
        if best == nil || f.minY < best!.minY { best = f }   // the top-most one (a tab over its chip)
    }
    guard let f = best else { fail("'\(a[3])' not found") }
    print(Int(f.minX), Int(f.minY), Int(f.width), Int(f.height))
case "dump":
    let max = a.count >= 4 ? Int(a[3]) ?? 12 : 12
    walk(app(a[2]), 0, max) { e, d in
        let role: String = attr(e, kAXRoleAttribute) ?? "?"
        let f = frame(e).map { "\(Int($0.minX)),\(Int($0.minY)) \(Int($0.width))x\(Int($0.height))" } ?? ""
        print(String(repeating: "  ", count: d) + role + " · " + names(e).joined(separator: " | ") + " · " + f)
    }
case "click":
    guard a.count >= 4, let x = Double(a[2]), let y = Double(a[3]) else { fail("click <x> <y> [right]") }
    let p = CGPoint(x: x, y: y), right = a.count >= 5 && a[4] == "right"
    post(.mouseMoved, p); usleep(80_000)
    post(right ? .rightMouseDown : .leftMouseDown, p, right ? .right : .left); usleep(60_000)
    post(right ? .rightMouseUp : .leftMouseUp, p, right ? .right : .left)
case "drag":
    guard a.count >= 6, let x1 = Double(a[2]), let y1 = Double(a[3]), let x2 = Double(a[4]), let y2 = Double(a[5])
    else { fail("drag <x1> <y1> <x2> <y2> [steps]") }
    let steps = a.count >= 7 ? Int(a[6]) ?? 24 : 24
    let from = CGPoint(x: x1, y: y1)
    post(.mouseMoved, from); usleep(120_000)
    post(.leftMouseDown, from); usleep(150_000)
    for i in 1...steps {
        let t = Double(i) / Double(steps)
        post(.leftMouseDragged, CGPoint(x: x1 + (x2 - x1) * t, y: y1 + (y2 - y1) * t)); usleep(25_000)
    }
    usleep(200_000)
    post(.leftMouseUp, CGPoint(x: x2, y: y2))
default:
    fail("unknown verb '\(a[1])'")
}
