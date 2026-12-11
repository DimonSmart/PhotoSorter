import AppKit
import CoreGraphics
import Foundation
import ImageIO

guard CommandLine.arguments.count == 4, let pid = Int(CommandLine.arguments[1]),
      let xamlWidth = Double(CommandLine.arguments[3]) else {
    fatalError("Expected application PID, screenshot path, and XAML width")
}
let path = CommandLine.arguments[2]
let deadline = Date().addingTimeInterval(30)
var windowID: Int?
var windowBounds = CGRect.zero
while Date() < deadline && windowID == nil {
    let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] ?? []
    let window = windows.first { window in
        (window[kCGWindowOwnerPID as String] as? Int) == pid &&
        (window[kCGWindowLayer as String] as? Int) == 0 &&
        (((window[kCGWindowBounds as String] as? [String: Any])?["Width"] as? NSNumber)?.doubleValue ?? 0) >= 100 &&
        (((window[kCGWindowBounds as String] as? [String: Any])?["Height"] as? NSNumber)?.doubleValue ?? 0) >= 100
    }
    windowID = window?[kCGWindowNumber as String] as? Int
    if let bounds = window?[kCGWindowBounds as String] as? [String: NSNumber],
       let x = bounds["X"], let y = bounds["Y"], let width = bounds["Width"], let height = bounds["Height"] {
        windowBounds = CGRect(x: x.doubleValue, y: y.doubleValue, width: width.doubleValue, height: height.doubleValue)
    }
    if windowID == nil { Thread.sleep(forTimeInterval: 0.5) }
}
guard let id = windowID else { fatalError("No visible application window") }
let displayBounds = CGDisplayBounds(CGMainDisplayID())
guard !windowBounds.isEmpty, displayBounds.insetBy(dx: -1, dy: -1).contains(windowBounds) else {
    fatalError("Application window \(windowBounds) extends outside display \(displayBounds)")
}
guard abs(windowBounds.width - xamlWidth) <= 3 else {
    fatalError("Native window width \(windowBounds.width) differs from XAML width \(xamlWidth)")
}
Thread.sleep(forTimeInterval: 3)

func colorCount(at path: String) -> Int {
guard let source = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil),
      let image = CGImageSourceCreateImageAtIndex(source, 0, nil),
      image.width >= 100, image.height >= 100 else { return 0 }
let width = image.width, height = image.height
var pixels = [UInt8](repeating: 0, count: width * height * 4)
let rendered = pixels.withUnsafeMutableBytes { bytes in
    guard let context = CGContext(data: bytes.baseAddress, width: width, height: height, bitsPerComponent: 8,
                              bytesPerRow: width * 4, space: CGColorSpaceCreateDeviceRGB(),
                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return false }
    context.draw(image, in: CGRect(x: 0, y: 0, width: CGFloat(width), height: CGFloat(height)))
    return true
}
guard rendered else { return 0 }
var colors = Set<UInt32>()
for y in stride(from: 0, to: height, by: 4) {
    for x in stride(from: 0, to: width, by: 4) {
        let i = (y * width + x) * 4
        colors.insert(UInt32(pixels[i]) << 16 | UInt32(pixels[i + 1]) << 8 | UInt32(pixels[i + 2]))
    }
}
return colors.count
}
let renderDeadline = Date().addingTimeInterval(40)
var colors = 0
repeat {
    let capture = Process()
    capture.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
    capture.arguments = ["-x", "-l", String(id), path]
    try capture.run()
    capture.waitUntilExit()
    if capture.terminationStatus == 0 { colors = colorCount(at: path) }
    if colors < 20 { Thread.sleep(forTimeInterval: 0.5) }
} while colors < 20 && Date() < renderDeadline
guard colors >= 20 else { fatalError("Application window could not be captured or was blank (\(colors) colors)") }
print("Rendered macOS window captured (\(colors) colors).")
