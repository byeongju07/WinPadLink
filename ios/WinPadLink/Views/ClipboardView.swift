import SwiftUI
import UIKit

struct ClipboardView: View {
    @EnvironmentObject var connection: HostConnection
    @Binding var showConnectSheet: Bool

    @State private var customText: String = ""

    var body: some View {
        VStack(spacing: 12) {
            // Auto Sync & Quick Push Card
            VStack(alignment: .leading, spacing: 10) {
                Toggle("앱 전환 및 복사 시 클립보드 자동 동기화", isOn: $connection.autoSyncClipboard)
                    .font(.system(size: 14, weight: .semibold))
                    .tint(.blue)

                HStack(spacing: 10) {
                    Button {
                        connection.pushLocalClipboardToHost(manual: true)
                    } label: {
                        Label("현재 iOS 클립보드 → PC 전송", systemImage: "arrow.up.doc.on.clipboard")
                            .font(.system(size: 13, weight: .bold))
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 11)
                            .background(connection.isConnected ? Color.blue : Color.gray.opacity(0.3))
                            .foregroundColor(.white)
                            .cornerRadius(10)
                    }
                    .disabled(!connection.isConnected)
                }
            }
            .padding(14)
            .background(Color(red: 0.10, green: 0.12, blue: 0.17))
            .cornerRadius(14)

            // Direct Text Send Box
            HStack(spacing: 8) {
                TextField("텍스트를 직접 입력해 PC 클립보드로 보내기...", text: $customText)
                    .padding(10)
                    .background(Color(red: 0.10, green: 0.12, blue: 0.17))
                    .foregroundColor(.white)
                    .cornerRadius(10)

                Button("전송") {
                    guard !customText.isEmpty else { return }
                    UIPasteboard.general.string = customText
                    connection.pushLocalClipboardToHost(manual: true)
                    customText = ""
                }
                .font(.system(size: 13, weight: .bold))
                .padding(.horizontal, 14)
                .padding(.vertical, 10)
                .background(Color.blue.opacity(0.85))
                .foregroundColor(.white)
                .cornerRadius(10)
                .disabled(!connection.isConnected || customText.isEmpty)
            }

            // Shared History List
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("최근 공유된 클립보드 내역")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(.gray)
                    Spacer()
                    if !connection.clipboardHistory.isEmpty {
                        Button("비우기") {
                            connection.clipboardHistory.removeAll()
                        }
                        .font(.caption)
                        .foregroundColor(.red.opacity(0.85))
                    }
                }

                if connection.clipboardHistory.isEmpty {
                    Spacer()
                    VStack(spacing: 8) {
                        Image(systemName: "doc.on.clipboard")
                            .font(.system(size: 36))
                            .foregroundColor(.gray.opacity(0.5))
                        Text("Windows에서 Ctrl+C(텍스트 또는 이미지 캡처)를 누르거나\niOS에서 복사 후 전송하면 여기에 표시됩니다.")
                            .font(.caption)
                            .foregroundColor(.gray)
                            .multilineTextAlignment(.center)
                    }
                    .frame(maxWidth: .infinity)
                    Spacer()
                } else {
                    ScrollView {
                        LazyVStack(spacing: 8) {
                            ForEach(connection.clipboardHistory) { item in
                                historyRow(item)
                            }
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
        .padding(14)
    }

    private func historyRow(_ item: ClipboardHistoryItem) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: item.source == "Windows PC" ? "laptopcomputer" : "ipad.and.iphone")
                .foregroundColor(item.source == "Windows PC" ? .green : .blue)
                .padding(.top, 3)

            VStack(alignment: .leading, spacing: 4) {
                HStack {
                    Text(item.source)
                        .font(.caption.bold())
                        .foregroundColor(.gray)
                    Text(item.timestamp, style: .time)
                        .font(.caption2)
                        .foregroundColor(.gray.opacity(0.7))
                }

                switch item.kind {
                case .text(let str):
                    Text(str)
                        .font(.system(size: 13))
                        .foregroundColor(.white)
                        .lineLimit(3)
                case .image(let img):
                    Image(uiImage: img)
                        .resizable()
                        .scaledToFit()
                        .frame(maxHeight: 110)
                        .cornerRadius(8)
                }
            }

            Spacer()

            Button {
                switch item.kind {
                case .text(let str):
                    UIPasteboard.general.string = str
                case .image(let img):
                    UIPasteboard.general.image = img
                }
            } label: {
                Text("복사")
                    .font(.caption.bold())
                    .padding(.horizontal, 10)
                    .padding(.vertical, 6)
                    .background(Color.white.opacity(0.12))
                    .foregroundColor(.white)
                    .cornerRadius(7)
            }
        }
        .padding(10)
        .background(Color(red: 0.10, green: 0.12, blue: 0.17))
        .cornerRadius(12)
    }
}
