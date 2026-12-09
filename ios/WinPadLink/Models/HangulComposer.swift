import Foundation

/// Standard Korean 2-Beolsik (두벌식) hardware keyboard automata for composing Hangul from laptop QWERTY keystrokes over Wi-Fi.
final class HangulComposer {
    private(set) var isKoreanMode: Bool = false

    // Choseong (19), Jungseong (21), Jongseong (28, index 0 = none)
    private var cho: Int = -1
    private var jung: Int = -1
    private var jong: Int = 0
    private var committed: String = ""

    private static let keyToCho: [Character: Int] = [
        "r": 0, "R": 1, "s": 2, "e": 3, "E": 4, "f": 5, "a": 6, "q": 7, "Q": 8,
        "t": 9, "T": 10, "d": 11, "w": 12, "W": 13, "c": 14, "z": 15, "x": 16, "v": 17, "g": 18
    ]

    private static let choJamo: [Character] = [
        "ㄱ", "ㄲ", "ㄴ", "ㄷ", "ㄸ", "ㄹ", "ㅁ", "ㅂ", "ㅃ",
        "ㅅ", "ㅆ", "ㅇ", "ㅈ", "ㅉ", "ㅊ", "ㅋ", "ㅌ", "ㅍ", "ㅎ"
    ]

    private static let jungJamo: [Character] = [
        "ㅏ", "ㅐ", "ㅑ", "ㅒ", "ㅓ", "ㅔ", "ㅕ", "ㅖ", "ㅗ", "ㅘ", "ㅙ",
        "ㅚ", "ㅛ", "ㅜ", "ㅝ", "ㅞ", "ㅟ", "ㅠ", "ㅡ", "ㅢ", "ㅣ"
    ]

    private static let choToJong: [Int: Int] = [
        0: 1, 1: 2, 2: 4, 3: 7, 5: 8, 6: 16, 7: 17, 9: 19,
        10: 20, 11: 21, 12: 22, 14: 23, 15: 24, 16: 25, 17: 26, 18: 27
    ]

    private static let jongToCho: [Int: Int] = [
        1: 0, 2: 1, 4: 2, 7: 3, 8: 5, 16: 6, 17: 7, 19: 9,
        20: 10, 21: 11, 22: 12, 23: 14, 24: 15, 25: 16, 26: 17, 27: 18
    ]

    var fullText: String {
        return committed + composingString
    }

    private var composingString: String {
        if cho >= 0 && jung >= 0 {
            let code = 0xAC00 + (cho * 21 + jung) * 28 + jong
            if let scalar = UnicodeScalar(code) {
                return String(Character(scalar))
            }
        } else if cho >= 0 {
            return String(Self.choJamo[cho])
        } else if jung >= 0 {
            return String(Self.jungJamo[jung])
        }
        return ""
    }

    func toggleLanguage() {
        flushComposing()
        isKoreanMode.toggle()
    }

    func setText(_ newText: String) {
        cho = -1
        jung = -1
        jong = 0
        committed = newText
    }

    func appendDirectText(_ str: String) {
        flushComposing()
        committed.append(str)
    }

    func clear() {
        cho = -1
        jung = -1
        jong = 0
        committed = ""
    }

    func backspace() {
        if jong > 0 {
            if let splitFirst = Self.splitCompoundJong(jong) {
                jong = splitFirst.0
            } else {
                jong = 0
            }
            return
        }
        if jung >= 0 {
            if let baseJung = Self.splitCompoundJung(jung) {
                jung = baseJung
            } else {
                jung = -1
            }
            return
        }
        if cho >= 0 {
            cho = -1
            return
        }
        if !committed.isEmpty {
            committed.removeLast()
        }
    }

    func inputCharacter(_ ch: Character) {
        guard isKoreanMode else {
            flushComposing()
            committed.append(ch)
            return
        }

        // Normalize uppercase letters that don't have distinct shift-jamo in 2-beolsik
        let norm: Character
        if ch.isUppercase && !"REQTWOP".contains(ch) {
            norm = Character(ch.lowercased())
        } else {
            norm = ch
        }

        if let cIdx = Self.keyToCho[norm] {
            inputConsonant(cIdx)
        } else if let vIdx = Self.singleKeyToJung(norm) {
            inputVowel(vIdx)
        } else {
            flushComposing()
            committed.append(ch)
        }
    }

    private func flushComposing() {
        let comp = composingString
        if !comp.isEmpty {
            committed.append(comp)
        }
        cho = -1
        jung = -1
        jong = 0
    }

    private func inputConsonant(_ cIdx: Int) {
        if cho < 0 && jung < 0 {
            cho = cIdx
            return
        }
        if cho >= 0 && jung < 0 {
            flushComposing()
            cho = cIdx
            return
        }
        if cho >= 0 && jung >= 0 && jong == 0 {
            if let j = Self.choToJong[cIdx] {
                jong = j
            } else {
                flushComposing()
                cho = cIdx
            }
            return
        }
        if cho >= 0 && jung >= 0 && jong > 0 {
            if let combined = Self.combineJong(jong, nextCho: cIdx) {
                jong = combined
            } else {
                flushComposing()
                cho = cIdx
            }
        }
    }

    private func inputVowel(_ vIdx: Int) {
        if cho < 0 && jung < 0 {
            jung = vIdx
            return
        }
        if cho >= 0 && jung < 0 {
            jung = vIdx
            return
        }
        if jung >= 0 && jong == 0 {
            if let combined = Self.combineJung(jung, vIdx) {
                jung = combined
            } else {
                flushComposing()
                jung = vIdx
            }
            return
        }
        if cho >= 0 && jung >= 0 && jong > 0 {
            // Move trailing consonant to next syllable's initial consonant!
            if let split = Self.splitCompoundJong(jong) {
                jong = split.0
                let nextCho = split.1
                flushComposing()
                cho = nextCho
                jung = vIdx
            } else if let nextCho = Self.jongToCho[jong] {
                jong = 0
                flushComposing()
                cho = nextCho
                jung = vIdx
            } else {
                flushComposing()
                jung = vIdx
            }
        }
    }

    private static func singleKeyToJung(_ c: Character) -> Int? {
        switch c {
        case "k": return 0   // ㅏ
        case "o": return 1   // ㅐ
        case "i": return 2   // ㅑ
        case "O": return 3   // ㅒ
        case "j": return 4   // ㅓ
        case "p": return 5   // ㅔ
        case "u": return 6   // ㅕ
        case "P": return 7   // ㅖ
        case "h": return 8   // ㅗ
        case "y": return 12  // ㅛ
        case "n": return 13  // ㅜ
        case "b": return 17  // ㅠ
        case "m": return 18  // ㅡ
        case "l": return 20  // ㅣ
        default: return nil
        }
    }

    private static func combineJung(_ first: Int, _ second: Int) -> Int? {
        switch (first, second) {
        case (8, 0): return 9    // ㅗ + ㅏ = ㅘ
        case (8, 1): return 10   // ㅗ + ㅐ = ㅙ
        case (8, 20): return 11  // ㅗ + ㅣ = ㅚ
        case (13, 4): return 14  // ㅜ + ㅓ = ㅝ
        case (13, 5): return 15  // ㅜ + ㅔ = ㅞ
        case (13, 20): return 16 // ㅜ + ㅣ = ㅟ
        case (18, 20): return 19 // ㅡ + ㅣ = ㅢ
        default: return nil
        }
    }

    private static func splitCompoundJung(_ v: Int) -> Int? {
        switch v {
        case 9, 10, 11: return 8
        case 14, 15, 16: return 13
        case 19: return 18
        default: return nil
        }
    }

    private static func combineJong(_ curJong: Int, nextCho: Int) -> Int? {
        switch (curJong, nextCho) {
        case (1, 9): return 3    // ㄱ + ㅅ = ㄳ
        case (4, 12): return 5   // ㄴ + ㅈ = ㄵ
        case (4, 18): return 6   // ㄴ + ㅎ = ㄶ
        case (8, 0): return 9    // ㄹ + ㄱ = ㄺ
        case (8, 6): return 10   // ㄹ + ㅁ = ㄻ
        case (8, 7): return 11   // ㄹ + ㅂ = ㄼ
        case (8, 9): return 12   // ㄹ + ㅅ = ㄽ
        case (8, 16): return 13  // ㄹ + ㅌ = ㄾ
        case (8, 17): return 14  // ㄹ + ㅍ = ㄿ
        case (8, 18): return 15  // ㄹ + ㅎ = ㅀ
        case (17, 9): return 18  // ㅂ + ㅅ = ㅄ
        default: return nil
        }
    }

    private static func splitCompoundJong(_ j: Int) -> (Int, Int)? {
        switch j {
        case 3: return (1, 9)
        case 5: return (4, 12)
        case 6: return (4, 18)
        case 9: return (8, 0)
        case 10: return (8, 6)
        case 11: return (8, 7)
        case 12: return (8, 9)
        case 13: return (8, 16)
        case 14: return (8, 17)
        case 15: return (8, 18)
        case 18: return (17, 9)
        default: return nil
        }
    }
}
