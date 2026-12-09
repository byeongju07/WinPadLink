import Foundation
import SwiftUI
import UIKit

final class HostConnection: ObservableObject {
    @AppStorage("savedHostIP") var savedHostIP: String = ""
    @AppStorage("savedHostPort") var savedHostPort: Int = 8765
    @AppStorage("autoSyncClipboard") var autoSyncClipboard: Bool = true
    @AppStorage("autoCopyLaptopTyping") var autoCopyLaptopTyping: Bool = true

    @Published var isConnected: Bool = false
    @Published var isReconnecting: Bool = false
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
    private var reconnectWorkItem: DispatchWorkItem?
    private var shouldStayConnected: Bool = false
    private var reconnectAttempt: Int = 0
    private var lastActivityTime: TimeInterval = Date().timeIntervalSince1970
    private var connectionGeneration: Int = 0

    // Latest-frame-only hardware JPEG decode pipeline (zero backlog, zero main-thread decode stall)
    private let decodeQueue = DispatchQueue(label: "com.winpadlink.framedecode", qos: .userInteractive)
    private let frameLock = NSLock()
    private var pendingFrameData: Data?
    private var isDecodingFrame: Bool = false

    // Input throttling (prevents 120Hz ProMotion touch drag flooding)
    private var lastMouseAbsSendTime: TimeInterval = 0
    private var lastMouseRelSendTime: TimeInterval = 0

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

    func autoConnectIfSaved() {
        if !isConnected && !savedHostIP.isEmpty {
            connect(ip: savedHostIP, port: savedHostPort)
        }
    }

    func connect(ip: String, port: Int = 8765) {
        let trimmedIp = ip.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedIp.isEmpty else { return }

        reconnectWorkItem?.cancel()
        reconnectWorkItem = nil
        shouldStayConnected = true
        reconnectAttempt = 0
        savedHostIP = trimmedIp
        savedHostPort = port

        openSocket(ip: trimmedIp, port: port)
    }

    private func openSocket(ip: String, port: Int) {
        teardownSocketOnly()
        connectionGeneration += 1
        let gen = connectionGeneration

        statusText = isReconnecting ? "\(ip) 재연결 중..." : "\(ip):\(port) 연결 중..."

        guard let url = URL(string: "ws://\(ip):\(port)/ws") else {
            statusText = "잘못된 주소 형식"
            shouldStayConnected = false
            return
        }

        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 6
        config.timeoutIntervalForResource = 3600
        config.waitsForConnectivity = false
        config.requestCachePolicy = .reloadIgnoringLocalCacheData

        let newSession = URLSession(configuration: config)
        let task = newSession.webSocketTask(with: url)
        task.maximumMessageSize = 16 * 1024 * 1024

        self.session = newSession
        self.webSocketTask = task
        self.lastActivityTime = Date().timeIntervalSince1970
        task.resume()

        isConnected = true
        isReconnecting = false
        statusText = "\(ip) 연결됨"
        startReceiveLoop(generation: gen)
        startPingTimer(generation: gen)
    }

    func disconnect() {
        shouldStayConnected = false
        isReconnecting = false
        reconnectAttempt = 0
        reconnectWorkItem?.cancel()
        reconnectWorkItem = nil
        teardownSocketOnly()
        isConnected = false
        pcControlActive = false
        fps = 0
        statusText = "연결 안 됨"
    }

    private func teardownSocketOnly() {
        pingTimer?.invalidate()
        pingTimer = nil
        webSocketTask?.cancel(with: .goingAway, reason: nil)
        webSocketTask = nil
        session?.invalidateAndCancel()
        session = nil

        frameLock.lock()
        pendingFrameData = nil
        frameLock.unlock()
    }

    private func handleConnectionDropped(generation: Int, reason: String) {
        guard generation == connectionGeneration else { return }
        teardownSocketOnly()
        isConnected = false
        pcControlActive = false
        fps = 0

        guard shouldStayConnected, !savedHostIP.isEmpty else {
            statusText = "연결 끊김"
            return
        }

        isReconnecting = true
        reconnectAttempt += 1
        let delay: TimeInterval = min(2.5, reconnectAttempt <= 2 ? 0.5 : (reconnectAttempt <= 5 ? 1.0 : 2.0))
        statusText = "자동 재연결 중... (\(savedHostIP))"

        let work = DispatchWorkItem { [weak self] in
            guard let self = self, self.shouldStayConnected, !self.savedHostIP.isEmpty else { return }
            self.openSocket(ip: self.savedHostIP, port: self.savedHostPort)
        }
        reconnectWorkItem?.cancel()
        reconnectWorkItem = work
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: work)
    }

    func handleAppBecameActive() {
        if shouldStayConnected && !isConnected && !savedHostIP.isEmpty {
            reconnectAttempt = 0
            openSocket(ip: savedHostIP, port: savedHostPort)
        } else if isConnected && autoSyncClipboard {
            pushLocalClipboardToHost(manual: false)
        }
    }

    private func startPingTimer(generation: Int) {
        pingTimer?.invalidate()
        pingTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
            guard let self = self, self.isConnected, generation == self.connectionGeneration else { return }

            // Watchdog: if no packet/frame/pong arrived for 5.5 seconds, proactively reconnect
            let idle = Date().timeIntervalSince1970 - self.lastActivityTime
            if idle > 5.5 {
                self.handleConnectionDropped(generation: generation, reason: "timeout")
                return
            }

            let nowMs = Date().timeIntervalSince1970 * 1000.0
            self.sendJSON(["type": "ping", "ts": nowMs])
        }
    }

    private func startReceiveLoop(generation: Int) {
        webSocketTask?.receive { [weak self] result in
            guard let self = self, generation == self.connectionGeneration else { return }
            switch result {
            case .success(let message):
                self.lastActivityTime = Date().timeIntervalSince1970
                self.reconnectAttempt = 0
                switch message {
                case .data(let data):
                    self.handleBinaryMessage(data)
                case .string(let text):
                    self.handleTextMessage(text)
                @unknown default:
                    break
                }
                self.startReceiveLoop(generation: generation)

            case .failure(let error):
                DispatchQueue.main.async {
                    self.handleConnectionDropped(generation: generation, reason: error.localizedDescription)
                }
            }
        }
    }

    private func handleBinaryMessage(_ data: Data) {
        guard data.count > 1 else { return }
        let kind = data[data.startIndex]
        let payload = data.subdata(in: (data.startIndex + 1)..<data.endIndex)

        if kind == 0x01 {
            // Latest-frame-only slot: replace any queued older frame so latency never builds up
            frameLock.lock()
            pendingFrameData = payload
            let shouldStart = !isDecodingFrame
            if shouldStart {
                isDecodingFrame = true
            }
            frameLock.unlock()

            if shouldStart {
                drainLatestFrameDecode()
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

    private func drainLatestFrameDecode() {
        decodeQueue.async { [weak self] in
            guard let self = self else { return }
            while true {
                self.frameLock.lock()
                guard let nextData = self.pendingFrameData else {
                    self.isDecodingFrame = false
                    self.frameLock.unlock()
                    return
                }
                self.pendingFrameData = nil
                self.frameLock.unlock()

                // Off-main-thread hardware JPEG decode via preparingForDisplay() (iOS 15+)
                guard let rawImg = UIImage(data: nextData) else { continue }
                let decodedImg = rawImg.preparingForDisplay() ?? rawImg
                let ratio = decodedImg.size.height > 0 ? (decodedImg.size.width / decodedImg.size.height) : (16.0 / 9.0)

                DispatchQueue.main.async {
                    self.currentFrame = decodedImg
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

        if vk == 0x15 || vk == 0x14 || (ctrl && vk == 0x20) {
            hangul.toggleLanguage()
            isKoreanInputMode = hangul.isKoreanMode
            lastReceivedKeyBadge = isKoreanInputMode ? "한/영 → 한글" : "한/영 → ENG"
            return
        }

        if ctrl {
            if vk == 0x43 {
                copyRemoteTypedTextToPasteboard()
                lastReceivedKeyBadge = "Ctrl+C (복사됨)"
            } else if vk == 0x41 {
                lastReceivedKeyBadge = "Ctrl+A"
            } else if vk == 0x08 {
                clearRemoteTypedText()
                lastReceivedKeyBadge = "전체 지움"
            }
            return
        }

        if vk == 0x08 {
            hangul.backspace()
            lastReceivedKeyBadge = "⌫"
            syncHangulTextToUi(forceCopy: false)
            return
        }

        if vk == 0x1B {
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

    func sendMouseAbs(x: Double, y: Double, force: Bool = false) {
        let now = Date().timeIntervalSince1970
        if !force && (now - lastMouseAbsSendTime) < 0.016 { return }
        lastMouseAbsSendTime = now
        let clampedX = min(1.0, max(0.0, x))
        let clampedY = min(1.0, max(0.0, y))
        sendJSON(["type": "mouse_abs", "x": clampedX, "y": clampedY])
    }

    func sendMouseRel(dx: Int, dy: Int) {
        guard dx != 0 || dy != 0 else { return }
        let now = Date().timeIntervalSince1970
        if (now - lastMouseRelSendTime) < 0.014 { return }
        lastMouseRelSendTime = now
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
