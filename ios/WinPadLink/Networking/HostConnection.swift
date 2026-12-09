import Foundation
import SwiftUI
import UIKit

final class HostConnection: ObservableObject {
    @AppStorage("savedHostIP") var savedHostIP: String = ""
    @AppStorage("savedHostPort") var savedHostPort: Int = 8765
    @AppStorage("autoSyncClipboard") var autoSyncClipboard: Bool = true
    @AppStorage("autoCopyLaptopTyping") var autoCopyLaptopTyping: Bool = true

    @Published var isConnected: Bool = false
    @Published var isScanning: Bool = false
    @Published var statusText: String = "연결 안 됨"
    @Published var hostName: String = ""
    @Published var discoveredHosts: [DiscoveredHost] = []

    @Published var currentFrame: UIImage?
    @Published var monitors: [HostMonitorInfo] = []
    @Published var activeMonitorIndex: Int = 0
    @Published var monitorAspectRatio: CGFloat = 16.0 / 9.0
    @Published var latencyMs: Int = 0
    @Published var fps: Int = 0

    // Laptop -> iPhone/iPad Keyboard & Mouse State
    @Published var pcControlActive: Bool = false
    @Published var bleConnectedCount: Int = 0
    @Published var remoteCursorNormX: Double = 0.5
    @Published var remoteCursorNormY: Double = 0.5
    @Published var remoteCursorPressed: Bool = false
    @Published var remoteMouseActionLabel: String = "대기 중"
    @Published var remoteTypedText: String = ""
    @Published var isKoreanInputMode: Bool = false
    @Published var lastReceivedKeyBadge: String = ""

    @Published var clipboardHistory: [ClipboardHistoryItem] = []

    private let hangul = HangulComposer()
    private var session: URLSession?
    private var webSocketTask: URLSessionWebSocketTask?
    private var pingTimer: Timer?
    private let decodeQueue = DispatchQueue(label: "com.winpadlink.framedecode", qos: .userInteractive)

    private var frameCounter: Int = 0
    private var lastFpsTimestamp: TimeInterval = Date().timeIntervalSince1970
    private var lastSyncedChangeCount: Int = UIPasteboard.general.changeCount

    init() {
        NotificationCenter.default.addObserver(
            forName: UIPasteboard.changedNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            guard let self = self, self.isConnected, self.autoSyncClipboard else { return }
            self.pushLocalClipboardToHost(manual: false)
        }
    }

    func scanHosts() {
        guard !isScanning else { return }
        isScanning = true
        HostDiscovery.scanLocalNetwork { [weak self] hosts in
            guard let self = self else { return }
            self.discoveredHosts = hosts
            self.isScanning = false
        }
    }

    func connect(ip: String, port: Int = 8765) {
        let trimmedIp = ip.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedIp.isEmpty else { return }

        disconnect()

        savedHostIP = trimmedIp
        savedHostPort = port
        statusText = "\(trimmedIp):\(port) 연결 중..."

        guard let url = URL(string: "ws://\(trimmedIp):\(port)/ws") else {
            statusText = "잘못된 주소 형식"
            return
        }

        let config = URLSessionConfiguration.default
        config.timeoutIntervalForRequest = 10
        let newSession = URLSession(configuration: config)
        let task = newSession.webSocketTask(with: url)
        task.maximumMessageSize = 32 * 1024 * 1024

        self.session = newSession
        self.webSocketTask = task
        task.resume()

        isConnected = true
        statusText = "\(trimmedIp) 연결됨"
        startReceiveLoop()
        startPingTimer()
    }

    func disconnect() {
        pingTimer?.invalidate()
        pingTimer = nil
        webSocketTask?.cancel(with: .goingAway, reason: nil)
        webSocketTask = nil
        session?.invalidateAndCancel()
        session = nil
        isConnected = false
        pcControlActive = false
        fps = 0
        statusText = "연결 안 됨"
    }

    func handleAppBecameActive() {
        if isConnected && autoSyncClipboard {
            pushLocalClipboardToHost(manual: false)
        }
    }

    private func startPingTimer() {
        pingTimer?.invalidate()
        pingTimer = Timer.scheduledTimer(withTimeInterval: 2.0, repeats: true) { [weak self] _ in
            guard let self = self, self.isConnected else { return }
            let nowMs = Date().timeIntervalSince1970 * 1000.0
            self.sendJSON(["type": "ping", "ts": nowMs])
        }
    }

    private func startReceiveLoop() {
        webSocketTask?.receive { [weak self] result in
            guard let self = self else { return }
            switch result {
            case .success(let message):
                switch message {
                case .data(let data):
                    self.handleBinaryMessage(data)
                case .string(let text):
                    self.handleTextMessage(text)
                @unknown default:
                    break
                }
                self.startReceiveLoop()

            case .failure(let error):
                DispatchQueue.main.async {
                    self.isConnected = false
                    self.pcControlActive = false
                    self.fps = 0
                    self.statusText = "연결 끊김 (\(error.localizedDescription))"
                }
            }
        }
    }

    private func handleBinaryMessage(_ data: Data) {
        guard data.count > 1 else { return }
        let kind = data[data.startIndex]
        let payload = data.subdata(in: (data.startIndex + 1)..<data.endIndex)

        if kind == 0x01 {
            decodeQueue.async { [weak self] in
                guard let self = self, let img = UIImage(data: payload) else { return }
                let ratio = img.size.height > 0 ? (img.size.width / img.size.height) : (16.0 / 9.0)
                DispatchQueue.main.async {
                    self.currentFrame = img
                    if abs(self.monitorAspectRatio - ratio) > 0.01 {
                        self.monitorAspectRatio = ratio
                    }
                    self.frameCounter += 1
                    let now = Date().timeIntervalSince1970
                    if now - self.lastFpsTimestamp >= 1.0 {
                        self.fps = self.frameCounter
                        self.frameCounter = 0
                        self.lastFpsTimestamp = now
                    }
                }
            }
        } else if kind == 0x02 {
            guard let img = UIImage(data: payload) else { return }
            DispatchQueue.main.async {
                UIPasteboard.general.image = img
                self.lastSyncedChangeCount = UIPasteboard.general.changeCount
                self.prependHistory(source: "Windows PC", kind: .image(img))
            }
        }
    }

    private func handleTextMessage(_ text: String) {
        guard let data = text.data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let type = json["type"] as? String else { return }

        DispatchQueue.main.async {
            switch type {
            case "host_info":
                self.hostName = (json["pcName"] as? String) ?? "Windows PC"
                self.activeMonitorIndex = (json["activeMonitor"] as? Int) ?? 0
                self.pcControlActive = (json["iosControlActive"] as? Bool) ?? false
                self.bleConnectedCount = (json["bleConnected"] as? Int) ?? 0
                if let w = json["width"] as? Int, let h = json["height"] as? Int, h > 0 {
                    self.monitorAspectRatio = CGFloat(w) / CGFloat(h)
                }
                if let rawList = json["monitors"] as? [[String: Any]] {
                    self.monitors = rawList.compactMap { item in
                        guard let idx = item["index"] as? Int,
                              let name = item["name"] as? String else { return nil }
                        let w = (item["width"] as? Int) ?? 1920
                        let h = (item["height"] as? Int) ?? 1080
                        let primary = (item["primary"] as? Bool) ?? false
                        return HostMonitorInfo(index: idx, name: name, width: w, height: h, isPrimary: primary)
                    }
                }
                self.statusText = "\(self.hostName) 연결됨"

            case "pc_control_state":
                self.pcControlActive = (json["active"] as? Bool) ?? false
                self.remoteMouseActionLabel = self.pcControlActive ? "노트북 마우스·키보드 수신 중" : "대기 중"

            case "pc_mouse_move":
                if let nx = json["nx"] as? Double, let ny = json["ny"] as? Double {
                    self.remoteCursorNormX = min(1.0, max(0.0, nx))
                    self.remoteCursorNormY = min(1.0, max(0.0, ny))
                } else if let dx = json["dx"] as? Int, let dy = json["dy"] as? Int {
                    self.remoteCursorNormX = min(1.0, max(0.0, self.remoteCursorNormX + Double(dx) / 1000.0))
                    self.remoteCursorNormY = min(1.0, max(0.0, self.remoteCursorNormY + Double(dy) / 800.0))
                }

            case "pc_mouse_btn":
                let btn = (json["button"] as? String) ?? "left"
                let down = (json["down"] as? Bool) ?? false
                self.remoteCursorPressed = down
                let korBtn = (btn == "right") ? "우클릭" : (btn == "middle" ? "휠클릭" : "좌클릭")
                self.remoteMouseActionLabel = down ? "\(korBtn) 누름" : "\(korBtn) 뗌"

            case "pc_mouse_wheel":
                let dy = (json["dy"] as? Int) ?? 0
                self.remoteMouseActionLabel = dy > 0 ? "휠 위로 스크롤" : "휠 아래로 스크롤"

            case "pc_key":
                self.handleIncomingLaptopKey(json)

            case "pc_text_input":
                if let str = json["text"] as? String, !str.isEmpty {
                    self.hangul.appendDirectText(str)
                    self.syncHangulTextToUi(forceCopy: true)
                }

            case "clipboard_text":
                if let clip = json["text"] as? String, !clip.isEmpty {
                    UIPasteboard.general.string = clip
                    self.lastSyncedChangeCount = UIPasteboard.general.changeCount
                    self.prependHistory(source: "Windows PC", kind: .text(clip))
                }

            case "pong":
                if let sentTs = json["ts"] as? Double {
                    let rtt = Int(max(1, (Date().timeIntervalSince1970 * 1000.0) - sentTs))
                    self.latencyMs = rtt
                }

            default:
                break
            }
        }
    }

    private func handleIncomingLaptopKey(_ json: [String: Any]) {
        guard let down = json["down"] as? Bool, down,
              let vk = json["vk"] as? Int else { return }

        let ctrl = (json["ctrl"] as? Bool) ?? false

        // Hangul/English switch: VK_HANGUL (0x15), CapsLock (0x14), or Ctrl+Space
        if vk == 0x15 || vk == 0x14 || (ctrl && vk == 0x20) {
            hangul.toggleLanguage()
            isKoreanInputMode = hangul.isKoreanMode
            lastReceivedKeyBadge = isKoreanInputMode ? "한/영 → 한글" : "한/영 → ENG"
            return
        }

        if ctrl {
            if vk == 0x43 { // Ctrl+C -> Copy received text to iOS Clipboard
                copyRemoteTypedTextToPasteboard()
                lastReceivedKeyBadge = "Ctrl+C (복사됨)"
            } else if vk == 0x41 { // Ctrl+A
                lastReceivedKeyBadge = "Ctrl+A"
            } else if vk == 0x08 { // Ctrl+Backspace -> Clear all
                clearRemoteTypedText()
                lastReceivedKeyBadge = "전체 지움"
            }
            return
        }

        if vk == 0x08 { // Backspace
            hangul.backspace()
            lastReceivedKeyBadge = "⌫"
            syncHangulTextToUi(forceCopy: false)
            return
        }

        if vk == 0x1B { // ESC
            lastReceivedKeyBadge = "ESC"
            return
        }

        if let chStr = json["char"] as? String, let firstChar = chStr.first {
            hangul.inputCharacter(firstChar)
            lastReceivedKeyBadge = chStr == "\n" ? "Enter" : (chStr == " " ? "Space" : chStr)
            syncHangulTextToUi(forceCopy: chStr == "\n")
        }
    }

    private func syncHangulTextToUi(forceCopy: Bool) {
        remoteTypedText = hangul.fullText
        if (autoCopyLaptopTyping || forceCopy) && !remoteTypedText.isEmpty {
            UIPasteboard.general.string = remoteTypedText
            lastSyncedChangeCount = UIPasteboard.general.changeCount
        }
    }

    func updateRemoteTypedTextManually(_ text: String) {
        hangul.setText(text)
        remoteTypedText = text
    }

    func clearRemoteTypedText() {
        hangul.clear()
        remoteTypedText = ""
    }

    func copyRemoteTypedTextToPasteboard() {
        guard !remoteTypedText.isEmpty else { return }
        UIPasteboard.general.string = remoteTypedText
        lastSyncedChangeCount = UIPasteboard.general.changeCount
    }

    func toggleRemoteKoreanMode() {
        hangul.toggleLanguage()
        isKoreanInputMode = hangul.isKoreanMode
    }

    func requestPcControl(_ active: Bool) {
        sendJSON(["type": "request_ios_control", "active": active ? 1 : 0])
    }

    private func prependHistory(source: String, kind: ClipboardHistoryItem.Kind) {
        let item = ClipboardHistoryItem(timestamp: Date(), source: source, kind: kind)
        clipboardHistory.insert(item, at: 0)
        if clipboardHistory.count > 25 {
            clipboardHistory.removeLast()
        }
    }

    // MARK: - Outgoing Commands

    func sendJSON(_ dict: [String: Any]) {
        guard isConnected,
              let data = try? JSONSerialization.data(withJSONObject: dict),
              let text = String(data: data, encoding: .utf8) else { return }
        webSocketTask?.send(.string(text)) { _ in }
    }

    func sendMouseAbs(x: Double, y: Double) {
        let clampedX = min(1.0, max(0.0, x))
        let clampedY = min(1.0, max(0.0, y))
        sendJSON(["type": "mouse_abs", "x": clampedX, "y": clampedY])
    }

    func sendMouseRel(dx: Int, dy: Int) {
        guard dx != 0 || dy != 0 else { return }
        sendJSON(["type": "mouse_rel", "dx": dx, "dy": dy])
    }

    func sendMouseButton(_ button: String, action: String) {
        sendJSON(["type": "mouse_btn", "button": button, "action": action])
    }

    func sendMouseWheel(dy: Int, dx: Int = 0) {
        sendJSON(["type": "mouse_wheel", "dy": dy, "dx": dx])
    }

    func sendKeyText(_ text: String) {
        guard !text.isEmpty else { return }
        sendJSON(["type": "key_text", "text": text])
    }

    func sendKeyVk(_ vk: Int, action: String = "tap") {
        sendJSON(["type": "key_vk", "vk": vk, "action": action])
    }

    func sendKeyCombo(_ combo: String) {
        sendJSON(["type": "key_combo", "combo": combo])
    }

    func selectMonitor(_ index: Int) {
        sendJSON(["type": "select_monitor", "index": index])
    }

    func setStreamPreset(_ preset: Int) {
        sendJSON(["type": "set_stream_preset", "preset": preset])
    }

    func pushLocalClipboardToHost(manual: Bool) {
        guard isConnected else { return }
        let pb = UIPasteboard.general
        if !manual && pb.changeCount == lastSyncedChangeCount {
            return
        }
        lastSyncedChangeCount = pb.changeCount

        if pb.hasImages, let img = pb.image, let pngData = img.pngData() {
            var packet = Data([0x02])
            packet.append(pngData)
            webSocketTask?.send(.data(packet)) { _ in }
            DispatchQueue.main.async {
                self.prependHistory(source: "내 iOS 기기", kind: .image(img))
            }
            return
        }

        if pb.hasStrings, let str = pb.string, !str.isEmpty {
            sendJSON(["type": "clipboard_text", "text": str])
            DispatchQueue.main.async {
                self.prependHistory(source: "내 iOS 기기", kind: .text(str))
            }
        }
    }
}
