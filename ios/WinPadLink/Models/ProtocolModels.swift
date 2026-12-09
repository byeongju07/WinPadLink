import Foundation
import UIKit

struct DiscoveredHost: Identifiable, Hashable {
    var id: String { "\(ip):\(port)" }
    let name: String
    let ip: String
    let port: Int
}

struct HostMonitorInfo: Identifiable, Hashable {
    var id: Int { index }
    let index: Int
    let name: String
    let width: Int
    let height: Int
    let isPrimary: Bool
}

struct ClipboardHistoryItem: Identifiable {
    enum Kind {
        case text(String)
        case image(UIImage)
    }

    let id = UUID()
    let timestamp: Date
    let source: String
    let kind: Kind
}
