import SwiftUI
import UIKit

struct TrackpadKeyboardView: View {
    @EnvironmentObject var connection: HostConnection
    @Binding var showConnectSheet: Bool

    // 0 = Laptop -> Phone/Pad (Primary), 1 = Phone/Pad -> Laptop (Auxiliary Trackpad)
    @State private var directionMode: Int = 0
    @State private var showBleGuideSheet: Bool = false
    @State private var copiedToast: Bool = false

    // Auxiliary reverse trackpad state
    @State private var sensitivity: Double = 1.8
    @State private var dragLock: Bool = false
    @State private var textInput: String = ""
    @State private var lastDragTranslation: CGSize = .zero
    @State private var didMoveDuringTouch: Bool = false
    @State private var lastScrollY: CGFloat = 0

    var body: some View {
        VStack(spacing: 10) {
            Picker("입력 방향", selection: $directionMode) {
                Text("노트북 → 폰/패드 전달 (기본)").tag(0)
                Text("폰/패드 → 노트북 제어").tag(1)
            }
            .pickerStyle(.segmented)

            if directionMode == 0 {
                laptopToIosReceiverView
            } else {
                iosToLaptopTrackpadView
            }
        }
        .padding(12)
        .sheet(isPresented: $showBleGuideSheet) {
            BleSetupGuideSheet(hostName: connection.hostName.isEmpty ? "노트북 이름" : connection.hostName)
        }
    }

    // MARK: - Primary View: Laptop Keyboard & Mouse -> Phone & Pad

    private var laptopToIosReceiverView: some View {
        VStack(spacing: 10) {
            // 1. Control Switch & System-wide BLE HID Status Card
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 10) {
                    Image(systemName: connection.pcControlActive ? "checkmark.circle.fill" : "laptopcomputer.and.ipad")
                        .font(.system(size: 24))
                        .foregroundColor(connection.pcControlActive ? .green : .blue)

                    VStack(alignment: .leading, spacing: 2) {
                        Text(connection.pcControlActive ? "노트북 키보드·마우스 입력 수신 중!" : "노트북 키보드·마우스 공유 대기 중")
                            .font(.system(size: 14, weight: .bold))
                            .foregroundColor(.white)
                        Text("노트북 마우스를 화면 끝으로 밀거나 [Ctrl + Alt + S] 또는 아래 버튼으로 전환")
                            .font(.system(size: 11))
                            .foregroundColor(.gray)
                    }
                    Spacer()
                }

                HStack(spacing: 8) {
                    Button {
                        if connection.isConnected {
                            connection.requestPcControl(!connection.pcControlActive)
                        } else {
                            showConnectSheet = true
                        }
                    } label: {
                        HStack {
                            Image(systemName: connection.pcControlActive ? "arrow.uturn.backward.circle.fill" : "cursorarrow.motionlines")
                            Text(connection.pcControlActive ? "입력 대상을 노트북으로 되돌리기" : "노트북 키보드·마우스 이 기기로 가져오기")
                        }
                        .font(.system(size: 13, weight: .bold))
                        .frame(maxWidth: .infinity)
                        .padding(.vertical, 11)
                        .background(connection.pcControlActive ? Color.green.opacity(0.85) : Color.blue)
                        .foregroundColor(.white)
                        .cornerRadius(10)
                    }

                    Button {
                        showBleGuideSheet = true
                    } label: {
                        HStack(spacing: 4) {
                            Image(systemName: "dot.radiowaves.left.and.right")
                            Text("전체 앱 제어 설정")
                        }
                        .font(.system(size: 12, weight: .semibold))
                        .padding(.horizontal, 12)
                        .padding(.vertical, 11)
                        .background(Color.white.opacity(0.12))
                        .foregroundColor(.white)
                        .cornerRadius(10)
                    }
                }
            }
            .padding(12)
            .background(Color(red: 0.10, green: 0.12, blue: 0.17))
            .cornerRadius(14)

            // 2. Live Keyboard & Mouse Status Strip
            HStack(spacing: 8) {
                Button {
                    connection.toggleRemoteKoreanMode()
                } label: {
                    Text(connection.isKoreanInputMode ? "한글 두벌식" : "ENG 영문")
                        .font(.system(size: 12, weight: .bold))
                        .padding(.horizontal, 10)
                        .padding(.vertical, 5)
                        .background(connection.isKoreanInputMode ? Color.blue : Color.white.opacity(0.14))
                        .foregroundColor(.white)
                        .cornerRadius(7)
                }

                Text("마우스: \(connection.remoteMouseActionLabel)")
                    .font(.system(size: 12))
                    .foregroundColor(.gray)
                    .lineLimit(1)

                Spacer()

                if !connection.lastReceivedKeyBadge.isEmpty {
                    Text("키 입력: \(connection.lastReceivedKeyBadge)")
                        .font(.system(size: 11, weight: .semibold, design: .monospaced))
                        .padding(.horizontal, 8)
                        .padding(.vertical, 4)
                        .background(Color.white.opacity(0.10))
                        .foregroundColor(.green)
                        .cornerRadius(6)
                }
            }

            // 3. Live Laptop Typing Canvas (Receives real-time Laptop Keyboard input over Wi-Fi + auto clipboard sync)
            ZStack(alignment: .topLeading) {
                RoundedRectangle(cornerRadius: 14)
                    .fill(Color(red: 0.09, green: 0.11, blue: 0.15))
                    .overlay(
                        RoundedRectangle(cornerRadius: 14)
                            .stroke(connection.pcControlActive ? Color.green.opacity(0.75) : Color.white.opacity(0.12), lineWidth: connection.pcControlActive ? 2 : 1)
                    )

                TextEditor(text: Binding(
                    get: { connection.remoteTypedText },
                    set: { val in connection.updateRemoteTypedTextManually(val) }
                ))
                .scrollContentBackground(.hidden)
                .padding(10)
                .font(.system(size: 16))
                .foregroundColor(.white)

                if connection.remoteTypedText.isEmpty {
                    Text("노트북에서 타이핑한 한글/영문 텍스트가 실시간으로 여기에 입력되며 자동 복사됩니다.\n\n• 홈 화면·카톡·사파리 등 모든 앱을 직접 제어하려면 우측 상단 [전체 앱 제어 설정] 안내에 따라 iOS 블루투스에서 노트북을 한 번만 연결해 주세요.\n• 한/영 전환: 노트북의 [한/영] 키 또는 [Ctrl + Space]")
                        .font(.system(size: 13))
                        .foregroundColor(.white.opacity(0.35))
                        .padding(16)
                        .allowsHitTesting(false)
                }
            }
            .frame(maxHeight: .infinity)

            // 4. Bottom Quick Actions for Received Text
            HStack(spacing: 8) {
                Toggle("타이핑 자동 클립보드 복사", isOn: $connection.autoCopyLaptopTyping)
                    .font(.system(size: 12, weight: .medium))
                    .tint(.blue)

                Spacer()

                Button {
                    connection.copyRemoteTypedTextToPasteboard()
                    copiedToast = true
                    DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) {
                        copiedToast = false
                    }
                } label: {
                    Label(copiedToast ? "복사됨!" : "복사", systemImage: "doc.on.doc")
                        .font(.system(size: 12, weight: .bold))
                        .padding(.horizontal, 12)
                        .padding(.vertical, 8)
                        .background(Color.blue)
                        .foregroundColor(.white)
                        .cornerRadius(8)
                }
                .disabled(connection.remoteTypedText.isEmpty)

                if !connection.remoteTypedText.isEmpty {
                    ShareLink(item: connection.remoteTypedText) {
                        Image(systemName: "square.and.arrow.up")
                            .font(.system(size: 13, weight: .bold))
                            .padding(.horizontal, 11)
                            .padding(.vertical, 8)
                            .background(Color.white.opacity(0.14))
                            .foregroundColor(.white)
                            .cornerRadius(8)
                    }
                }

                Button {
                    connection.clearRemoteTypedText()
                } label: {
                    Text("지우기")
                        .font(.system(size: 12, weight: .semibold))
                        .padding(.horizontal, 11)
                        .padding(.vertical, 8)
                        .background(Color.red.opacity(0.25))
                        .foregroundColor(.red)
                        .cornerRadius(8)
                }
                .disabled(connection.remoteTypedText.isEmpty)
            }
        }
    }

    // MARK: - Secondary Auxiliary View: Phone/Pad -> Laptop Trackpad

    private var iosToLaptopTrackpadView: some View {
        VStack(spacing: 10) {
            HStack(spacing: 8) {
                ZStack {
                    RoundedRectangle(cornerRadius: 18)
                        .fill(Color(red: 0.10, green: 0.12, blue: 0.17))
                        .overlay(
                            RoundedRectangle(cornerRadius: 18)
                                .stroke(dragLock ? Color.blue : Color.white.opacity(0.12), lineWidth: dragLock ? 2 : 1)
                        )

                    VStack(spacing: 6) {
                        Image(systemName: "hand.draw.fill")
                            .font(.system(size: 26))
                            .foregroundColor(.white.opacity(0.22))
                        Text("보조 모드: 폰/패드 터치로 노트북 마우스 제어")
                            .font(.caption)
                            .foregroundColor(.white.opacity(0.35))
                    }
                }
                .gesture(
                    DragGesture(minimumDistance: 0)
                        .onChanged { val in
                            let dx = Int((val.translation.width - lastDragTranslation.width) * sensitivity)
                            let dy = Int((val.translation.height - lastDragTranslation.height) * sensitivity)
                            if abs(dx) >= 1 || abs(dy) >= 1 {
                                didMoveDuringTouch = true
                                connection.sendMouseRel(dx: dx, dy: dy)
                                lastDragTranslation = val.translation
                            }
                        }
                        .onEnded { _ in
                            if !didMoveDuringTouch {
                                connection.sendMouseButton("left", action: "click")
                            }
                            lastDragTranslation = .zero
                            didMoveDuringTouch = false
                        }
                )

                ZStack {
                    RoundedRectangle(cornerRadius: 14)
                        .fill(Color(red: 0.13, green: 0.15, blue: 0.21))
                    VStack(spacing: 8) {
                        Image(systemName: "chevron.up")
                        Text("휠")
                            .font(.caption2.bold())
                        Image(systemName: "chevron.down")
                    }
                    .foregroundColor(.gray)
                }
                .frame(width: 44)
                .gesture(
                    DragGesture(minimumDistance: 1)
                        .onChanged { val in
                            let delta = val.translation.height - lastScrollY
                            if abs(delta) >= 6 {
                                connection.sendMouseWheel(dy: Int(-delta * 6))
                                lastScrollY = val.translation.height
                            }
                        }
                        .onEnded { _ in
                            lastScrollY = 0
                        }
                )
            }
            .frame(maxHeight: .infinity)

            HStack(spacing: 8) {
                mouseActionButton("좌클릭") { connection.sendMouseButton("left", action: "click") }
                mouseActionButton(dragLock ? "드래그 잠금 중" : "드래그 잠금", highlighted: dragLock) {
                    dragLock.toggle()
                    connection.sendMouseButton("left", action: dragLock ? "down" : "up")
                }
                mouseActionButton("우클릭") { connection.sendMouseButton("right", action: "click") }
            }

            HStack(spacing: 8) {
                TextField("노트북으로 타이핑할 텍스트...", text: $textInput)
                    .padding(10)
                    .background(Color(red: 0.11, green: 0.13, blue: 0.18))
                    .foregroundColor(.white)
                    .cornerRadius(10)
                    .submitLabel(.send)
                    .onSubmit { sendTypedTextToPc() }

                Button("전송") { sendTypedTextToPc() }
                    .font(.system(size: 13, weight: .bold))
                    .padding(.horizontal, 14)
                    .padding(.vertical, 10)
                    .background(Color.blue)
                    .foregroundColor(.white)
                    .cornerRadius(10)
            }
        }
    }

    private func sendTypedTextToPc() {
        guard !textInput.isEmpty else { return }
        connection.sendKeyText(textInput)
        textInput = ""
    }

    private func mouseActionButton(_ title: String, highlighted: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 13, weight: .semibold))
                .frame(maxWidth: .infinity)
                .padding(.vertical, 11)
                .background(highlighted ? Color.blue : Color(red: 0.14, green: 0.16, blue: 0.22))
                .foregroundColor(.white)
                .cornerRadius(10)
        }
    }
}

struct BleSetupGuideSheet: View {
    let hostName: String
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            List {
                Section("1단계: 블루투스 연결 (최초 1회)") {
                    Label("Windows 노트북에서 WinPadLinkHost.exe를 실행하면 BLE 키보드·마우스 신호가 자동으로 켜집니다.", systemImage: "1.circle.fill")
                    Label("이 기기의 [설정 > Bluetooth]를 열고 하단 기타 기기에서 '\(hostName)'을(를) 탭해 페어링하세요.", systemImage: "2.circle.fill")
                }

                Section("2단계: 아이패드 vs 아이폰 마우스 커서 설정") {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("iPad (아이패드)")
                            .font(.headline)
                            .foregroundColor(.blue)
                        Text("별도 설정 없이 블루투스 페어링 즉시 원형 마우스 커서와 키보드 입력이 홈 화면·모든 앱에서 바로 동작합니다.")
                            .font(.footnote)
                            .foregroundColor(.secondary)
                    }
                    .padding(.vertical, 4)

                    VStack(alignment: .leading, spacing: 6) {
                        Text("iPhone (아이폰)")
                            .font(.headline)
                            .foregroundColor(.green)
                        Text("아이폰에서 마우스 포인터(커서)를 화면에 표시하려면 iOS 정책상 아래 설정을 켜야 합니다:\n[설정 > 손쉬운 사용 > 터치 > AssistiveTouch > 켜기]\n(키보드 타이핑은 AssistiveTouch 없이도 모든 앱에서 바로 작동합니다.)")
                            .font(.footnote)
                            .foregroundColor(.secondary)
                    }
                    .padding(.vertical, 4)
                }

                Section("3단계: 노트북과 폰/패드 사이 자연스러운 전환") {
                    Label("노트북 마우스를 오른쪽 화면 끝(변경 가능)으로 밀거나 [Ctrl + Alt + S]를 누르면 즉시 폰/패드 제어로 넘어옵니다.", systemImage: "arrow.left.and.right.square.fill")
                    Label("한/영 전환은 노트북의 [한/영] 키 또는 [Ctrl + Space]로 동작하며, [Ctrl + C / V]도 iOS 복사·붙여넣기(⌘C / ⌘V)로 자동 변환됩니다.", systemImage: "globe")
                }
            }
            .navigationTitle("전체 앱 키보드·마우스 제어")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("확인") { dismiss() }
                }
            }
        }
    }
}
