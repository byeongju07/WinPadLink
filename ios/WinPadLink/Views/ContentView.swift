import SwiftUI

struct ContentView: View {
    @EnvironmentObject var connection: HostConnection
    @State private var selectedTab: Int = 0
    @State private var isMonitorFullscreen: Bool = false
    @State private var showConnectSheet: Bool = false

    var body: some View {
        GeometryReader { fullGeo in
            ZStack {
                Color(red: 0.05, green: 0.06, blue: 0.09)
                    .ignoresSafeArea()

                VStack(spacing: 0) {
                    if !isMonitorFullscreen {
                        topHeaderBar
                    }

                    Group {
                        switch selectedTab {
                        case 0:
                            MonitorView(isFullscreen: $isMonitorFullscreen, showConnectSheet: $showConnectSheet)
                        case 1:
                            TrackpadKeyboardView(showConnectSheet: $showConnectSheet)
                        default:
                            ClipboardView(showConnectSheet: $showConnectSheet)
                        }
                    }
                    .frame(maxWidth: .infinity, maxHeight: .infinity)

                    if !isMonitorFullscreen {
                        bottomTabBar
                    }
                }

                // Live Laptop Mouse Pointer Overlay inside the app when Laptop -> iOS Control is active
                if connection.isConnected && connection.pcControlActive {
                    laptopCursorOverlay(in: fullGeo.size)
                }
            }
        }
        .statusBarHidden(isMonitorFullscreen)
        .persistentSystemOverlays(isMonitorFullscreen ? .hidden : .automatic)
        .sheet(isPresented: $showConnectSheet) {
            ConnectSheetView()
                .environmentObject(connection)
        }
        .onAppear {
            if !connection.isConnected {
                connection.autoConnectIfSaved()
                connection.scanHosts()
            }
        }
    }

    private func laptopCursorOverlay(in size: CGSize) -> some View {
        let x = CGFloat(connection.remoteCursorNormX) * size.width
        let y = CGFloat(connection.remoteCursorNormY) * size.height

        return ZStack {
            Circle()
                .fill(connection.remoteCursorPressed ? Color.green.opacity(0.65) : Color.white.opacity(0.28))
                .frame(width: connection.remoteCursorPressed ? 34 : 26, height: connection.remoteCursorPressed ? 34 : 26)
                .overlay(
                    Circle()
                        .stroke(Color.green, lineWidth: 2)
                )
                .shadow(color: .black.opacity(0.6), radius: 4)
        }
        .position(x: x, y: y)
        .allowsHitTesting(false)
    }

    private var appVersionString: String {
        (Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String) ?? "1.1.0"
    }

    private var topHeaderBar: some View {
        HStack(spacing: 8) {
            Circle()
                .fill(connection.isConnected ? Color.green : Color.orange)
                .frame(width: 9, height: 9)

            Text(connection.isConnected ? connection.statusText : "Windows PC 미연결")
                .font(.system(size: 13, weight: .semibold))
                .foregroundColor(.white)
                .lineLimit(1)

            Text("v\(appVersionString)")
                .font(.system(size: 10, weight: .semibold, design: .monospaced))
                .padding(.horizontal, 6)
                .padding(.vertical, 2)
                .background(Color.white.opacity(0.10))
                .foregroundColor(.gray)
                .cornerRadius(4)

            if connection.pcControlActive {
                Text("노트북 입력 수신 중")
                    .font(.system(size: 11, weight: .bold))
                    .padding(.horizontal, 8)
                    .padding(.vertical, 3)
                    .background(Color.green.opacity(0.85))
                    .foregroundColor(.white)
                    .cornerRadius(6)
            } else if connection.isConnected {
                Text("\(connection.fps) FPS · \(connection.latencyMs)ms")
                    .font(.system(size: 11, weight: .medium, design: .monospaced))
                    .foregroundColor(.gray)
            }

            Spacer()

            Button {
                showConnectSheet = true
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: connection.isConnected ? "wifi" : "plus.circle.fill")
                    Text(connection.isConnected ? "연결 설정" : "PC 연결")
                }
                .font(.system(size: 12, weight: .semibold))
                .padding(.horizontal, 11)
                .padding(.vertical, 6)
                .background(connection.isConnected ? Color.white.opacity(0.12) : Color.blue)
                .foregroundColor(.white)
                .cornerRadius(8)
            }
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(Color(red: 0.09, green: 0.11, blue: 0.15))
    }

    private var bottomTabBar: some View {
        HStack(spacing: 0) {
            tabButton(index: 0, icon: "display.2", title: "듀얼 모니터")
            tabButton(index: 1, icon: "keyboard.fill", title: "키보드·마우스")
            tabButton(index: 2, icon: "doc.on.clipboard.fill", title: "클립보드")
        }
        .padding(.top, 6)
        .padding(.bottom, 4)
        .background(Color(red: 0.09, green: 0.11, blue: 0.15))
    }

    private func tabButton(index: Int, icon: String, title: String) -> some View {
        let active = (selectedTab == index)
        return Button {
            selectedTab = index
        } label: {
            VStack(spacing: 3) {
                Image(systemName: icon)
                    .font(.system(size: 18, weight: .semibold))
                Text(title)
                    .font(.system(size: 11, weight: active ? .bold : .regular))
            }
            .foregroundColor(active ? Color.blue : Color.gray)
            .frame(maxWidth: .infinity)
            .padding(.vertical, 4)
        }
    }
}

struct ConnectSheetView: View {
    @EnvironmentObject var connection: HostConnection
    @Environment(\.dismiss) private var dismiss

    @State private var ipInput: String = ""
    @State private var portInput: String = "8765"

    var body: some View {
        NavigationStack {
            List {
                Section("수동 IP 연결 (Wi-Fi 또는 USB 핫스팟)") {
                    HStack {
                        Text("PC IP")
                            .foregroundColor(.gray)
                            .frame(width: 55, alignment: .leading)
                        TextField("예: 192.168.0.10", text: $ipInput)
                            .keyboardType(.decimalPad)
                            .autocorrectionDisabled()
                    }
                    HStack {
                        Text("포트")
                            .foregroundColor(.gray)
                            .frame(width: 55, alignment: .leading)
                        TextField("8765", text: $portInput)
                            .keyboardType(.numberPad)
                    }

                    Button {
                        let port = Int(portInput) ?? 8765
                        connection.connect(ip: ipInput, port: port)
                        dismiss()
                    } label: {
                        HStack {
                            Spacer()
                            Text("이 주소로 연결")
                                .fontWeight(.bold)
                            Spacer()
                        }
                    }
                    .disabled(ipInput.trimmingCharacters(in: .whitespaces).isEmpty)
                }

                Section {
                    if connection.isScanning {
                        HStack(spacing: 10) {
                            ProgressView()
                            Text("같은 네트워크의 Windows PC 검색 중...")
                                .foregroundColor(.secondary)
                        }
                    } else if connection.discoveredHosts.isEmpty {
                        Text("자동 검색된 PC가 없습니다.\nWindows에서 WinPadLinkHost.exe를 실행하고 방화벽 허용을 확인해 주세요.")
                            .font(.footnote)
                            .foregroundColor(.secondary)
                    } else {
                        ForEach(connection.discoveredHosts) { host in
                            Button {
                                ipInput = host.ip
                                portInput = "\(host.port)"
                                connection.connect(ip: host.ip, port: host.port)
                                dismiss()
                            } label: {
                                HStack {
                                    Image(systemName: "laptopcomputer")
                                        .foregroundColor(.blue)
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(host.name)
                                            .fontWeight(.semibold)
                                            .foregroundColor(.primary)
                                        Text("\(host.ip):\(host.port)")
                                            .font(.caption)
                                            .foregroundColor(.secondary)
                                    }
                                    Spacer()
                                    Text("연결")
                                        .font(.caption.bold())
                                        .padding(.horizontal, 10)
                                        .padding(.vertical, 5)
                                        .background(Color.blue.opacity(0.2))
                                        .foregroundColor(.blue)
                                        .cornerRadius(6)
                                }
                            }
                        }
                    }
                } header: {
                    HStack {
                        Text("자동 검색된 Windows 노트북")
                        Spacer()
                        Button("다시 검색") {
                            connection.scanHosts()
                        }
                        .font(.caption)
                    }
                }

                if connection.isConnected {
                    Section("현재 연결 관리") {
                        if !connection.monitors.isEmpty {
                            Picker("전송 모니터", selection: Binding(
                                get: { connection.activeMonitorIndex },
                                set: { idx in connection.selectMonitor(idx) }
                            )) {
                                ForEach(connection.monitors) { mon in
                                    Text(mon.name).tag(mon.index)
                                }
                            }
                        }

                        Button(role: .destructive) {
                            connection.disconnect()
                            dismiss()
                        } label: {
                            HStack {
                                Spacer()
                                Text("연결 끊기")
                                Spacer()
                            }
                        }
                    }
                }
            }
            .navigationTitle("Windows 노트북 연결")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("닫기") { dismiss() }
                }
            }
            .onAppear {
                ipInput = connection.savedHostIP
                portInput = "\(connection.savedHostPort)"
                connection.scanHosts()
            }
        }
    }
}
