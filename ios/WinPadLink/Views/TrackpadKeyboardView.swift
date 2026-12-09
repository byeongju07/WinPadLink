import SwiftUI

struct TrackpadKeyboardView: View {
    @EnvironmentObject var connection: HostConnection
    @Binding var showConnectSheet: Bool

    @State private var sensitivity: Double = 1.8
    @State private var dragLock: Bool = false
    @State private var textInput: String = ""
    @State private var ctrlLocked: Bool = false
    @State private var altLocked: Bool = false
    @State private var shiftLocked: Bool = false

    @State private var lastDragTranslation: CGSize = .zero
    @State private var didMoveDuringTouch: Bool = false
    @State private var lastScrollY: CGFloat = 0

    var body: some View {
        VStack(spacing: 10) {
            // Trackpad + Scroll Strip
            HStack(spacing: 8) {
                // Main Trackpad Surface
                ZStack {
                    RoundedRectangle(cornerRadius: 18)
                        .fill(Color(red: 0.10, green: 0.12, blue: 0.17))
                        .overlay(
                            RoundedRectangle(cornerRadius: 18)
                                .stroke(dragLock ? Color.blue : Color.white.opacity(0.12), lineWidth: dragLock ? 2 : 1)
                        )

                    VStack(spacing: 6) {
                        Image(systemName: "hand.draw.fill")
                            .font(.system(size: 28))
                            .foregroundColor(.white.opacity(0.22))
                        Text(connection.isConnected ? "터치하여 마우스 커서 이동 · 탭하여 좌클릭" : "먼저 상단 [PC 연결]을 눌러 연결하세요")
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

                // Right-edge Dedicated Scroll Bar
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

            // Mouse Buttons + Sensitivity
            HStack(spacing: 8) {
                mouseActionButton("좌클릭") {
                    connection.sendMouseButton("left", action: "click")
                }
                mouseActionButton(dragLock ? "드래그 잠금 중" : "드래그 잠금", highlighted: dragLock) {
                    dragLock.toggle()
                    connection.sendMouseButton("left", action: dragLock ? "down" : "up")
                }
                mouseActionButton("우클릭") {
                    connection.sendMouseButton("right", action: "click")
                }
            }

            HStack(spacing: 8) {
                Text("커서 속도")
                    .font(.caption)
                    .foregroundColor(.gray)
                Slider(value: $sensitivity, in: 0.8...3.5)
                    .tint(.blue)
            }
            .padding(.horizontal, 4)

            // Windows Special Key Row
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 6) {
                    modifierKey("Ctrl", active: ctrlLocked, vk: 0x11) { ctrlLocked.toggle() }
                    modifierKey("Alt", active: altLocked, vk: 0x12) { altLocked.toggle() }
                    modifierKey("Shift", active: shiftLocked, vk: 0x10) { shiftLocked.toggle() }
                    specialKey("Win", vk: 0x5B)
                    specialKey("ESC", vk: 0x1B)
                    specialKey("Tab", vk: 0x09)
                    specialKey("한/영", vk: 0x15)
                    comboKey("복사", combo: "copy")
                    comboKey("붙여넣기", combo: "paste")
                    specialKey("←", vk: 0x25)
                    specialKey("↑", vk: 0x26)
                    specialKey("↓", vk: 0x28)
                    specialKey("→", vk: 0x27)
                    specialKey("⌫", vk: 0x08)
                    specialKey("Enter", vk: 0x0D)
                }
            }

            // Text Input to Windows + BLE Tip
            HStack(spacing: 8) {
                TextField("Windows로 타이핑할 텍스트 (한글/영문)...", text: $textInput)
                    .padding(10)
                    .background(Color(red: 0.11, green: 0.13, blue: 0.18))
                    .foregroundColor(.white)
                    .cornerRadius(10)
                    .submitLabel(.send)
                    .onSubmit {
                        sendTypedText()
                    }

                Button {
                    sendTypedText()
                } label: {
                    Text("입력")
                        .font(.system(size: 14, weight: .bold))
                        .padding(.horizontal, 16)
                        .padding(.vertical, 10)
                        .background(Color.blue)
                        .foregroundColor(.white)
                        .cornerRadius(10)
                }
            }

            Text("팁: 반대로 Windows 노트북의 마우스·키보드로 이 기기를 제어하려면 PC 프로그램에서 [BLE 마우스·키보드 켜기] 후 iOS 블루투스에서 연결하세요.")
                .font(.system(size: 11))
                .foregroundColor(.gray)
                .multilineTextAlignment(.leading)
                .frame(maxWidth: .infinity, alignment: .leading)
        }
        .padding(12)
    }

    private func sendTypedText() {
        guard !textInput.isEmpty else { return }
        connection.sendKeyText(textInput)
        textInput = ""
        releaseLockedModifiers()
    }

    private func releaseLockedModifiers() {
        if ctrlLocked { ctrlLocked = false; connection.sendKeyVk(0x11, action: "up") }
        if altLocked { altLocked = false; connection.sendKeyVk(0x12, action: "up") }
        if shiftLocked { shiftLocked = false; connection.sendKeyVk(0x10, action: "up") }
    }

    private func mouseActionButton(_ title: String, highlighted: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 13, weight: .semibold))
                .frame(maxWidth: .infinity)
                .padding(.vertical, 12)
                .background(highlighted ? Color.blue : Color(red: 0.14, green: 0.16, blue: 0.22))
                .foregroundColor(.white)
                .cornerRadius(10)
        }
    }

    private func modifierKey(_ title: String, active: Bool, vk: Int, toggle: @escaping () -> Void) -> some View {
        Button {
            toggle()
            connection.sendKeyVk(vk, action: !active ? "down" : "up")
        } label: {
            Text(title)
                .font(.system(size: 12, weight: .bold))
                .padding(.horizontal, 11)
                .padding(.vertical, 8)
                .background(active ? Color.blue : Color.white.opacity(0.12))
                .foregroundColor(.white)
                .cornerRadius(8)
        }
    }

    private func specialKey(_ title: String, vk: Int) -> some View {
        Button {
            connection.sendKeyVk(vk, action: "tap")
            releaseLockedModifiers()
        } label: {
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .padding(.horizontal, 11)
                .padding(.vertical, 8)
                .background(Color.white.opacity(0.12))
                .foregroundColor(.white)
                .cornerRadius(8)
        }
    }

    private func comboKey(_ title: String, combo: String) -> some View {
        Button {
            connection.sendKeyCombo(combo)
        } label: {
            Text(title)
                .font(.system(size: 12, weight: .semibold))
                .padding(.horizontal, 11)
                .padding(.vertical, 8)
                .background(Color.blue.opacity(0.25))
                .foregroundColor(.white)
                .cornerRadius(8)
        }
    }
}
