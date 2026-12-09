import Foundation
import Darwin

enum HostDiscovery {
    static let discoveryPort: UInt16 = 8766

    static func scanLocalNetwork(completion: @escaping ([DiscoveredHost]) -> Void) {
        DispatchQueue.global(qos: .userInitiated).async {
            var found: [String: DiscoveredHost] = [:]
            let fd = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP)
            guard fd >= 0 else {
                DispatchQueue.main.async { completion([]) }
                return
            }
            defer { close(fd) }

            var broadcast: Int32 = 1
            _ = setsockopt(fd, SOL_SOCKET, SO_BROADCAST, &broadcast, socklen_t(MemoryLayout<Int32>.size))

            var tv = timeval(tv_sec: 0, tv_usec: 120_000)
            _ = setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

            let probeData = Array("WINPADLINK_DISCOVER".utf8)
            var targets: [String] = ["255.255.255.255"]

            let localIPs = getLocalIPv4Addresses()
            for ip in localIPs {
                let parts = ip.split(separator: ".")
                if parts.count == 4 {
                    let prefix = "\(parts[0]).\(parts[1]).\(parts[2])"
                    targets.append("\(prefix).255")
                    for hostOctet in 1...254 {
                        targets.append("\(prefix).\(hostOctet)")
                    }
                }
            }

            // Also probe standard iPhone Personal Hotspot gateway ranges
            for hostOctet in 1...15 {
                targets.append("172.20.10.\(hostOctet)")
            }

            for targetIp in targets {
                var dest = sockaddr_in()
                dest.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
                dest.sin_family = sa_family_t(AF_INET)
                dest.sin_port = discoveryPort.bigEndian
                guard inet_pton(AF_INET, targetIp, &dest.sin_addr) == 1 else { continue }

                _ = probeData.withUnsafeBytes { rawBuf in
                    withUnsafePointer(to: &dest) { sinPtr in
                        sinPtr.withMemoryRebound(to: sockaddr.self, capacity: 1) { saPtr in
                            sendto(fd, rawBuf.baseAddress, rawBuf.count, 0, saPtr, socklen_t(MemoryLayout<sockaddr_in>.size))
                        }
                    }
                }
            }

            let deadline = Date().addingTimeInterval(0.85)
            var recvBuf = [UInt8](repeating: 0, count: 512)

            while Date() < deadline {
                var senderSin = sockaddr_in()
                var senderLen = socklen_t(MemoryLayout<sockaddr_in>.size)
                let n = withUnsafeMutablePointer(to: &senderSin) { sinPtr in
                    sinPtr.withMemoryRebound(to: sockaddr.self, capacity: 1) { saPtr in
                        recvfrom(fd, &recvBuf, recvBuf.count, 0, saPtr, &senderLen)
                    }
                }

                if n > 0 {
                    let text = String(decoding: recvBuf[0..<Int(n)], as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                    // Format: WINPADLINK_HOST|<PCName>|<Port>
                    let fields = text.split(separator: "|").map(String.init)
                    if fields.count >= 3, fields[0] == "WINPADLINK_HOST" {
                        var addrCopy = senderSin.sin_addr
                        var ipChars = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                        inet_ntop(AF_INET, &addrCopy, &ipChars, socklen_t(INET_ADDRSTRLEN))
                        let senderIp = String(cString: ipChars)
                        let port = Int(fields[2]) ?? 8765
                        let host = DiscoveredHost(name: fields[1], ip: senderIp, port: port)
                        found[host.id] = host
                    }
                }
            }

            let sorted = found.values.sorted { $0.name < $1.name }
            DispatchQueue.main.async {
                completion(sorted)
            }
        }
    }

    static func getLocalIPv4Addresses() -> [String] {
        var results: [String] = []
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifaddr) == 0, let firstAddr = ifaddr else { return results }
        defer { freeifaddrs(ifaddr) }

        var ptr: UnsafeMutablePointer<ifaddrs>? = firstAddr
        while let current = ptr {
            let flags = Int32(current.pointee.ifa_flags)
            if (flags & IFF_UP) != 0,
               (flags & IFF_LOOPBACK) == 0,
               let addr = current.pointee.ifa_addr,
               addr.pointee.sa_family == UInt8(AF_INET) {
                var hostname = [CChar](repeating: 0, count: Int(NI_MAXHOST))
                if getnameinfo(addr, socklen_t(addr.pointee.sa_len), &hostname, socklen_t(hostname.count), nil, 0, NI_NUMERICHOST) == 0 {
                    let ip = String(cString: hostname)
                    if !ip.hasPrefix("169.254.") && !results.contains(ip) {
                        results.append(ip)
                    }
                }
            }
            ptr = current.pointee.ifa_next
        }
        return results
    }
}
