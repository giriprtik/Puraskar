import SwiftUI
import UIKit
import Capacitor
import VisionKit

public struct CapacitorView: UIViewControllerRepresentable {
    public func makeUIViewController(context: Context) -> CAPBridgeViewController {
        BillBoxBridgeViewController()
    }

    public func updateUIViewController(_ vc: CAPBridgeViewController, context: Context) {}
}

/// Registers BillBox's own native plugins (they live in the app target, not in an npm package).
class BillBoxBridgeViewController: CAPBridgeViewController {
    override func capacitorDidLoad() {
        bridge?.registerPluginInstance(DocScanPlugin())
    }
}

/// Apple's document camera (VisionKit): finds the bill's edges, tells the user to move closer / hold still,
/// captures automatically and straightens the page. JS: registerPlugin('DocScan').scan() → { base64 } | { cancelled }.
@objc(DocScanPlugin)
public class DocScanPlugin: CAPPlugin, CAPBridgedPlugin, VNDocumentCameraViewControllerDelegate {
    public let identifier = "DocScanPlugin"
    public let jsName = "DocScan"
    public let pluginMethods: [CAPPluginMethod] = [
        CAPPluginMethod(name: "isAvailable", returnType: CAPPluginReturnPromise),
        CAPPluginMethod(name: "scan", returnType: CAPPluginReturnPromise),
    ]
    private var pending: CAPPluginCall?

    @objc func isAvailable(_ call: CAPPluginCall) {
        call.resolve(["available": VNDocumentCameraViewController.isSupported])
    }

    @objc func scan(_ call: CAPPluginCall) {
        guard VNDocumentCameraViewController.isSupported else { call.reject("Document camera not available on this device."); return }
        pending = call
        DispatchQueue.main.async {
            let vc = VNDocumentCameraViewController()
            vc.delegate = self
            self.bridge?.viewController?.present(vc, animated: true)
        }
    }

    public func documentCameraViewController(_ controller: VNDocumentCameraViewController, didFinishWith scan: VNDocumentCameraScan) {
        controller.dismiss(animated: true)
        // A long bill may be scanned as several pages: stack them into one tall image.
        var pages: [UIImage] = []
        for i in 0..<scan.pageCount { pages.append(scan.imageOfPage(at: i)) }
        guard let image = DocScanPlugin.stack(pages), let data = image.jpegData(compressionQuality: 0.88) else {
            pending?.reject("No page was scanned."); pending = nil; return
        }
        pending?.resolve(["base64": data.base64EncodedString(), "pages": scan.pageCount])
        pending = nil
    }

    public func documentCameraViewControllerDidCancel(_ controller: VNDocumentCameraViewController) {
        controller.dismiss(animated: true)
        pending?.resolve(["cancelled": true]); pending = nil
    }

    public func documentCameraViewController(_ controller: VNDocumentCameraViewController, didFailWithError error: Error) {
        controller.dismiss(animated: true)
        pending?.reject(error.localizedDescription); pending = nil
    }

    /// Scales pages to at most 2000 px wide and stacks them vertically.
    static func stack(_ pages: [UIImage]) -> UIImage? {
        guard !pages.isEmpty else { return nil }
        let width = min(2000, pages.map { $0.size.width }.max() ?? 2000)
        let sized = pages.map { p -> (UIImage, CGSize) in
            let s = width / p.size.width
            return (p, CGSize(width: width, height: p.size.height * s))
        }
        let height = sized.reduce(0) { $0 + $1.1.height }
        let format = UIGraphicsImageRendererFormat()
        format.scale = 1
        return UIGraphicsImageRenderer(size: CGSize(width: width, height: height), format: format).image { _ in
            var y: CGFloat = 0
            for (p, size) in sized { p.draw(in: CGRect(x: 0, y: y, width: size.width, height: size.height)); y += size.height }
        }
    }
}
