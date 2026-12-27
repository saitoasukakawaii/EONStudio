import Foundation

/// JSON documents belong to projects, not to the UI. Unknown nested solver fields survive round trips.
enum StudioJSON: Codable, Sendable, Equatable, ExpressibleByStringLiteral, ExpressibleByDictionaryLiteral,
                 ExpressibleByIntegerLiteral, ExpressibleByFloatLiteral, ExpressibleByBooleanLiteral, ExpressibleByArrayLiteral {
    case null, bool(Bool), number(Double), string(String), array([Self]), object([String:Self])
    init(stringLiteral value: String) { self = .string(value) }
    init(integerLiteral value: Int) { self = .number(Double(value)) }
    init(floatLiteral value: Double) { self = .number(value) }
    init(booleanLiteral value: Bool) { self = .bool(value) }
    init(dictionaryLiteral entries: (String, Self)...) { self = .object(Dictionary(uniqueKeysWithValues: entries)) }
    init(arrayLiteral elements: Self...) { self = .array(elements) }
    init(from decoder: Decoder) throws {
        let field = try decoder.singleValueContainer()
        if field.decodeNil() { self = .null }
        else if let value = try? field.decode(Double.self) { self = .number(value) }
        else if let value = try? field.decode(String.self) { self = .string(value) }
        else if let value = try? field.decode(Bool.self) { self = .bool(value) }
        else if let value = try? field.decode([String:StudioJSON].self) { self = .object(value) }
        else { self = .array(try field.decode([StudioJSON].self)) }
    }
    func encode(to encoder: Encoder) throws {
        var field = encoder.singleValueContainer()
        switch self {
        case .null: try field.encodeNil()
        case .bool(let b): try field.encode(b)
        case .number(let n): try field.encode(n)
        case .string(let s): try field.encode(s)
        case .array(let a): try field.encode(a)
        case .object(let o): try field.encode(o)
        }
    }
    init(data: Data) throws { self = try JSONDecoder().decode(Self.self,from:data) }
    init(json: String) throws { try self.init(data: Data(json.utf8)) }
    func data(pretty: Bool = false) throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = pretty ? [.prettyPrinted,.sortedKeys,.withoutEscapingSlashes] : [.withoutEscapingSlashes]
        return try encoder.encode(self)
    }
    var pretty: String { String(decoding:(try? data(pretty:true)) ?? Data(), as:UTF8.self) }
    var text: String {
        switch self {
        case .string(let s): return s
        case .bool(let b): return b ? "true" : "false"
        case .number(let n): return n == n.rounded() && abs(n)<1e15 ? String(Int(n)) : String(n)
        default: return ""
        }
    }
    var double: Double? {
        if case let .number(n) = self { return n }
        return Double(text)
    }
    var value: Double { double ?? 0 }
    var int: Int { Int(exactly:value) ?? 0 }
    var flag: Bool { self == .bool(true) }
    var isNull: Bool { self == .null }
    var items: [Self] { if case .array(let a) = self { return a }; return [] }
    var numbers: [Double] { items.map(\.value) }
    var fields: [String:Self] { if case .object(let o) = self { return o }; return [:] }
    var keys: [String] { fields.keys.sorted() }
    subscript(_ key: String) -> Self {
        get { fields[key] ?? .null }
        set {
            var object = fields
            if newValue.isNull { object.removeValue(forKey:key) }
            else { object[key] = newValue }
            self = .object(object)
        }
    }
    subscript(_ index: Int) -> Self {
        get { items.indices.contains(index) ? items[index] : .null }
        set {
            var array = items
            guard array.indices.contains(index) else { return }
            array[index] = newValue
            self = .array(array)
        }
    }
    func with(_ key:String,_ newValue:Self) -> Self { var copy = self; copy[key] = newValue; return copy }
    static func strings(_ strings:[String]) -> Self { .array(strings.map(Self.string)) }
    static func values(_ numbers:[Double]) -> Self { .array(numbers.map(Self.number)) }
    static func integer(_ n:Int) -> Self { .number(Double(n)) }
}

typealias SJ = StudioJSON
