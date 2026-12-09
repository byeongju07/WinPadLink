import SwiftUI

struct MonitorView: View {
    @EnvironmentObject var connection: HostConnection
    @Binding var isFullscreen: Bool
    @Binding var showConnectSheet: Bool

    @State private var rightClickMode: Bool = false
    @State private var zoomMode: Bool = false
    @State private var zoomScale: CGFloat = 1.0
    @State private var lastZoomScale: CGFloat = 1.0
    @State private var panOffset: CGSize = .zero
    @State private var lastPanOffset: CGSize = .zero
    @State private var isDraggingMouse: Bool = false
    @State private var showQuickKeyboard: Bool = false
    @State private var quickText: String = ""
    @State private var showFloatingControls: Bool = true
    @State private var selectedPreset: Int = 1

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()

            if connection.isConnected, let frame = connection.currentFrame {
                GeometryReader { geo in
                    let fitted = calculateFittedRect(in: geo.size, aspect: connection.monitorAspectRatio)

                    ZStack {
                        Image(uiImage: frame)
                            .resizable()
                            .interpolation(.high)
                            .aspectRatio(contentMode: .fit)
                            .frame(width: fitted.width, height: fitted.height)
                            .scaleEffect(zoomScale)
                            .offset(panOffset)
                            .gesture(zoomMode ? zoomAndPanGesture : nil)
                            .overlay(
                                Group {
                                    if !zoomMode {
                                        MonitorTouchOverlay(
                                            rightClickMode: rightClickMode,
                                            onTapAt: { nx, ny in
                                                connection.sendMouseAbs(x: nx, y: ny, force: true)
                                                connection.sendMouseButton(rightClickMode ? "right" : "left", action: "click")
                                            },
                                            onDoubleTapAt: { nx, ny in
                                                connection.sendMouseAbs(x: nx, y: ny, force: true)
                                                connection.sendMouseButton("left", action: "double")
                                            },
                                            onLongPressAt: { nx, ny in
                                                connection.sendMouseAbs(x: nx, y: ny, force: true)
                                                connection.sendMouseButton("right", action: "click")
                                            },
                                            onDragStart: { nx, ny in
                                                isDraggingMouse = true
                                                connection.sendMouseAbs(x: nx, y: ny, force: true)
                                                connection.sendMouseButton(rightClickMode ? "right" : "left", action: "down")
                                            },
                                            onDragMove: { nx, ny in
                                                connection.sendMouseAbs(x: nx, y: ny)
                                            },
                                            onDragEnd: {
                                                if isDraggingMouse {
                                                    connection.sendMouseButton(rightClickMode ? "right" : "left", action: "up")
                                                    isDraggingMouse = false
                                                }
                                            }
                                        )
                                    }
                                }
                            )
                    }
                    .frame(width: geo.size.width, height: geo.size.height)
                }
                .ignoresSafeArea(edges: isFullscreen ? .all : [])
            } else if connection.isConnected {
                VStack(spacing: 12) {
                    ProgressView()
                        .tint(.white)
                    Text("Windows 화면 프레임 수신 대기 중...")
                        .font(.subheadline)
                        .foregroundColor(.gray)
                }
            } else {
                disconnectedPlaceholder
            }

            // Floating HUD Toolbar
            if connection.isConnected {
                VStack {
                    HStack {
                        if showFloatingControls {
                            floatingToolbar
                        }
                        Spacer()
                        Button {
                            withAnimation(.easeInOut(duration: 0.18)) {
                                showFloatingControls.toggle()
                            }
                        } label: {
                            Image(systemName: showFloatingControls ? "chevron.up.circle.fill" : "slider.horizontal.3")
                                .font(.system(size: 18))
                                .foregroundColor(.white.opacity(0.85))
                                .padding(8)
                                .background(Color.black.opacity(0.55))
                                .clipShape(Circle())
                        }
                    }
                    .padding(.horizontal, 12)
                    .padding(.top, isFullscreen ? 10 : 6)

                    Spacer()

                    if showQuickKeyboard {
                        quickKeyboardBar
                            .padding(.horizontal, 12)
                            .padding(.bottom, 10)
                    }
                }
            }
        }
    }

    private var floatingToolbar: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                Button {
                    isFullscreen.toggle()
                } label: {
                    Label(isFullscreen ? "창 모드" : "전체화면", systemImage: isFullscreen ? "arrow.down.right.and.arrow.up.left" : "arrow.up.left.and.arrow.down.right")
                }
                .buttonStyle(HudChipStyle(active: isFullscreen))

                Button {
                    rightClickMode.toggle()
                } label: {
                    Label(rightClickMode ? "우클릭" : "좌클릭", systemImage: "computermouse.fill")
                }
                .buttonStyle(HudChipStyle(active: rightClickMode))

                Button {
                    zoomMode.toggle()
                    if !zoomMode {
                        zoomScale = 1.0
                        lastZoomScale = 1.0
                        panOffset = .zero
                        lastPanOffset = .zero
                    }
                } label: {
                    Label(zoomMode ? "확대/이동 켜짐" : "터치 입력", systemImage: zoomMode ? "magnifyingglass" : "hand.tap.fill")
                }
                .buttonStyle(HudChipStyle(active: zoomMode))

                Button {
                    showQuickKeyboard.toggle()
                } label: {
                    Label("키보드", systemImage: "keyboard")
                }
                .buttonStyle(HudChipStyle(active: showQuickKeyboard))

                if connection.monitors.count > 1 {
                    Menu {
                        ForEach(connection.monitors) { mon in
                            Button {
                                connection.selectMonitor(mon.index)
                            } label: {
                                HStack {
                                    Text(mon.name)
                                    if mon.index == connection.activeMonitorIndex {
                                        Image(systemName: "checkmark")
                                    }
                                }
                            }
                        }
                    } label: {
                        Label("모니터 \(connection.activeMonitorIndex + 1)", systemImage: "display.2")
                            .font(.system(size: 12, weight: .semibold))
                            .padding(.horizontal, 10)
                            .padding(.vertical, 6)
                            .background(Color.black.opacity(0.65))
                            .foregroundColor(.white)
                            .cornerRadius(8)
                    }
                }

                Menu {
                    Button("빠름 (저지연)") { selectedPreset = 0; connection.setStreamPreset(0) }
                    Button("균형 (권장)") { selectedPreset = 1; connection.setStreamPreset(1) }
                    Button("선명함 (원본 화질)") { selectedPreset = 2; connection.setStreamPreset(2) }
                } label: {
                    Label("화질", systemImage: "sparkles.tv")
                        .font(.system(size: 12, weight: .semibold))
                        .padding(.horizontal, 10)
                        .padding(.vertical, 6)
                        .background(Color.black.opacity(0.65))
                        .foregroundColor(.white)
                        .cornerRadius(8)
                }
            }
        }
    }

    private var quickKeyboardBar: some View {
        VStack(spacing: 6) {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    quickKey("ESC") { connection.sendKeyVk(0x1B) }
                    quickKey("Win") { connection.sendKeyVk(0x5B) }
                    quickKey("한/영") { connection.sendKeyVk(0x15) }
                    quickKey("복사") { connection.sendKeyCombo("copy") }
                    quickKey("붙여넣기") { connection.sendKeyCombo("paste") }
                    quickKey("실행취소") { connection.sendKeyCombo("undo") }
                    quickKey("Alt+Tab") { connection.sendKeyCombo("alt_tab") }
                    quickKey("⌫") { connection.sendKeyVk(0x08) }
                    quickKey("Enter") { connection.sendKeyVk(0x0D) }
                }
            }

            HStack(spacing: 8) {
                TextField("Windows로 입력할 텍스트 (한글/영문)...", text: $quickText)
                    .textFieldStyle(.roundedBorder)
                    .submitLabel(.send)
                    .onSubmit {
                        submitQuickText()
                    }

                Button("전송") {
                    submitQuickText()
                }
                .font(.system(size: 13, weight: .bold))
                .padding(.horizontal, 14)
                .padding(.vertical, 8)
                .background(Color.blue)
                .foregroundColor(.white)
                .cornerRadius(8)
            }
        }
        .padding(10)
        .background(Color(red: 0.09, green: 0.11, blue: 0.16).opacity(0.94))
        .cornerRadius(12)
    }

    private func submitQuickText() {
        guard !quickText.isEmpty else { return }
        connection.sendKeyText(quickText)
        quickText = ""
    }

    private func quickKey(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .padding(.horizontal, 10)
                .padding(.vertical, 6)
                .background(Color.white.opacity(0.14))
                .foregroundColor(.white)
                .cornerRadius(7)
        }
    }

    private var zoomAndPanGesture: some Gesture {
        SimultaneousGesture(
            MagnificationGesture()
                .onChanged { val in
                    zoomScale = min(4.0, max(1.0, lastZoomScale * val))
                }
                .onEnded { _ in
                    lastZoomScale = zoomScale
                    if zoomScale <= 1.02 {
                        zoomScale = 1.0
                        lastZoomScale = 1.0
                        panOffset = .zero
                        lastPanOffset = .zero
                    }
                },
            DragGesture()
                .onChanged { val in
                    guard zoomScale > 1.0 else { return }
                    panOffset = CGSize(
                        width: lastPanOffset.width + val.translation.width,
                        height: lastPanOffset.height + val.translation.height
                    )
                }
                .onEnded { _ in
                    lastPanOffset = panOffset
                }
        )
    }

    private var disconnectedPlaceholder: some View {
        VStack(spacing: 16) {
            Image(systemName: "display.2")
                .font(.system(size: 52))
                .foregroundColor(.blue)
            Text("듀얼 모니터 준비 완료")
                .font(.title3.bold())
                .foregroundColor(.white)
            Text("Windows 노트북에서 WinPadLinkHost.exe를 실행한 뒤\n아래 버튼을 눌러 연결하세요.")
                .font(.subheadline)
                .foregroundColor(.gray)
                .multilineTextAlignment(.center)
                .padding(.horizontal, 28)

            Button {
                showConnectSheet = true
            } label: {
                Text("Windows 노트북 연결하기")
                    .font(.system(size: 15, weight: .bold))
                    .padding(.horizontal, 24)
                    .padding(.vertical, 12)
                    .background(Color.blue)
                    .foregroundColor(.white)
                    .cornerRadius(12)
            }
        }
    }

    private func calculateFittedRect(in container: CGSize, aspect: CGFloat) -> CGSize {
        guard container.width > 0, container.height > 0, aspect > 0 else {
            return container
        }
        let containerAspect = container.width / container.height
        if containerAspect > aspect {
            let h = container.height
            return CGSize(width: h * aspect, height: h)
        } else {
            let w = container.width
            return CGSize(width: w, height: w / aspect)
        }
    }
}

struct MonitorTouchOverlay: View {
    let rightClickMode: Bool
    let onTapAt: (Double, Double) -> Void
    let onDoubleTapAt: (Double, Double) -> Void
    let onLongPressAt: (Double, Double) -> Void
    let onDragStart: (Double, Double) -> Void
    let onDragMove: (Double, Double) -> Void
    let onDragEnd: () -> Void

    @State private var dragging = false
    @State private var lastTapTime: Date = .distantPast
    @State private var lastTapNormalized: (Double, Double) = (0, 0)

    var body: some View {
        GeometryReader { geo in
            Color.white.opacity(0.001)
                .gesture(
                    DragGesture(minimumDistance: 0)
                        .onChanged { value in
                            let nx = Double(value.location.x / max(1, geo.size.width))
                            let ny = Double(value.location.y / max(1, geo.size.height))
                            let dist = hypot(value.translation.width, value.translation.height)
                            if !dragging && dist > 6 {
                                dragging = true
                                let sx = Double(value.startLocation.x / max(1, geo.size.width))
                                let sy = Double(value.startLocation.y / max(1, geo.size.height))
                                onDragStart(sx, sy)
                            }
                            if dragging {
                                onDragMove(nx, ny)
                            }
                        }
                        .onEnded { value in
                            let nx = Double(value.location.x / max(1, geo.size.width))
                            let ny = Double(value.location.y / max(1, geo.size.height))
                            if dragging {
                                onDragMove(nx, ny)
                                onDragEnd()
                                dragging = false
                            } else {
                                let now = Date()
                                if now.timeIntervalSince(lastTapTime) < 0.28,
                                   hypot(nx - lastTapNormalized.0, ny - lastTapNormalized.1) < 0.05 {
                                    onDoubleTapAt(nx, ny)
                                    lastTapTime = .distantPast
                                } else {
                                    onTapAt(nx, ny)
                                    lastTapTime = now
                                    lastTapNormalized = (nx, ny)
                                }
                            }
                        }
                )
                .simultaneousGesture(
                    LongPressGesture(minimumDuration: 0.55)
                        .sequenced(before: DragGesture(minimumDistance: 0))
                        .onEnded { value in
                            if case .second(true, let drag?) = value {
                                let nx = Double(drag.location.x / max(1, geo.size.width))
                                let ny = Double(drag.location.y / max(1, geo.size.height))
                                onLongPressAt(nx, ny)
                            }
                        }
                )
        }
    }
}

struct HudChipStyle: ButtonStyle {
    let active: Bool

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 12, weight: .semibold))
            .padding(.horizontal, 10)
            .padding(.vertical, 6)
            .background(active ? Color.blue.opacity(0.88) : Color.black.opacity(0.65))
            .foregroundColor(.white)
            .cornerRadius(8)
            .opacity(configuration.isPressed ? 0.75 : 1.0)
    }
}
