"""Shows C# values in GDB as C# has them: strings, arrays, spans, lists, dictionaries, enums and boxed values.

    (gdb) source tools/gdb/dotos.py

ILC describes a program to GDB as C++: a string is a length and one character, and List<string> is
DotOS_Corlib_System_Collections_Generic_List_1<String>. The memory of the program may be damaged, or not the program's at all, so
nothing in it is believed: lengths are checked, no more is read than is shown, and no chain is followed.
"""

import re

import gdb
import gdb.printing
import gdb.types

KEYWORDS = {
    "Bool": "bool", "Char": "char", "Int8": "sbyte", "UInt8": "byte", "Int16": "short", "UInt16": "ushort", "Int32": "int",
    "UInt32": "uint", "Int64": "long", "UInt64": "ulong", "IntPtr": "nint", "UIntPtr": "nuint", "Single": "float", "Double": "double",
    "Object": "object", "String": "string", "Void": "void", "System___Canon": "object", "Decimal": "decimal",
}

# As numbers: the type of the same name has no field to show.
INTEGERS = {"Int8": (8, True), "UInt8": (8, False), "Int16": (16, True), "UInt16": (16, False), "Int32": (32, True), "UInt32": (32, False),
            "Int64": (64, True), "UInt64": (64, False), "IntPtr": (64, True), "UIntPtr": (64, False)}
OTHERS = {"Bool": "bool", "Char": "char16_t", "Single": "float", "Double": "double"}

LIST = "DotOS_Corlib_System_Collections_Generic_List_1<"
DICTIONARY = "DotOS_Corlib_System_Collections_Generic_Dictionary_2<"
SPANS = ("DotOS_Corlib_System_Span_1<", "DotOS_Corlib_System_ReadOnlySpan_1<")
NULLABLE = "DotOS_Corlib_System_Nullable_1<"
ARRAY = "__Array<"
BOXED = "Boxed_"

LENGTH_OFFSET = 8           # in a string and an array, after the method table
MOST_LENGTH = 0x7FFFFFC7    # the longest array of .NET
MOST_TEXT = 0x3FFFFFDF      # and its longest string
GDB_DEPTH = 20              # GDB's own `print max-depth`
DEPTH = 2


class Damaged(Exception):
    """What was read cannot be what it should be."""


# ---- names -----------------------------------------------------------------------------------------------------------------------------

_names = {}


def readable(name):
    """C#'s name for the one that ILC made up."""
    if name not in _names:
        _names[name] = _readable(name)
    return _names[name]


def _readable(name):
    name = name.strip()
    if name in KEYWORDS:
        return KEYWORDS[name]
    if name.startswith(ARRAY) and name.endswith(">"):
        return readable(name[len(ARRAY):-1]) + "[]"
    at = name.find("<")
    if at < 0 or not name.endswith(">"):
        return _short(name)
    arguments = ", ".join(readable(each) for each in _arguments(name[at + 1:-1]))
    return re.sub(r"_[0-9]+$", "", _short(name[:at])) + "<" + arguments + ">"


def _arguments(text):
    """Apart at each double underscore that is in no inner <>; "System___Canon" has one of its own."""
    parts, depth, start, at = [], 0, 0, 0
    while at < len(text):
        if text.startswith("System___Canon", at):
            at += len("System___Canon")
            continue
        depth += {"<": 1, ">": -1}.get(text[at], 0)
        if depth == 0 and text.startswith("__", at) and at > start:
            parts.append(text[start:at])
            at += 2
            start = at
            continue
        at += 1
    return parts + [text[start:]]


def _short(name):
    """Without assembly and namespace, which are joined to it with underscores. A nested type keeps the one that it is in."""
    parts = name.split("_")
    for count in range(1, len(parts)):
        if parts[count] and not parts[count].isdigit() and _is_type("_".join(parts[:count])):
            return ".".join(each for each in [parts[count - 1]] + parts[count:] if not each.isdigit())
    last = len(parts) - 1
    while last > 0 and (parts[last].isdigit() or not parts[last]):
        last -= 1
    return "_".join(parts[last:])


def _is_type(name):
    try:
        gdb.lookup_type(name)
        return True
    except gdb.error:
        return False


# ---- memory ----------------------------------------------------------------------------------------------------------------------------

def _address(value):
    """Of what a reference, a pointer or an object is at. Nothing is read there."""
    code = value.type.strip_typedefs().code
    if code in (gdb.TYPE_CODE_REF, gdb.TYPE_CODE_RVALUE_REF):
        value = value.referenced_value()
    elif code == gdb.TYPE_CODE_PTR:
        return int(value)
    return int(value.address) if value.address is not None else None


def _bytes(address, count):
    try:
        return gdb.selected_inferior().read_memory(address, count).tobytes()
    except (gdb.error, OverflowError, ValueError):
        raise Damaged("nothing can be read at 0x%x" % address)


def _int32(address):
    order = "little" if "little" in gdb.execute("show endian", to_string=True) else "big"
    return int.from_bytes(_bytes(address, 4), order, signed=True)


def _length(number, most=MOST_LENGTH):
    number = int(number)
    if number < 0 or number > most:
        raise Damaged("it has the length %d" % number)
    return number


def _shown(length):
    """No more elements are read than GDB shows, and one to let it say that there are more."""
    limit = gdb.parameter("print elements")
    return length if not limit else min(length, limit + 1)


def _at(address, kind):
    return gdb.Value(address).cast(kind.pointer()).dereference()


def _real_type(address):
    """The name that the object's method table has in the program file."""
    table = int(_at(address, gdb.lookup_type("unsigned long")))
    symbol = gdb.execute("info symbol 0x%x" % table, to_string=True)
    # GDB reads the name as C++'s or leaves it as it is, as `print asm-demangle` and the symbol's own start have it.
    found = re.match(r"(?:vtable for |(?:__SealedVTable__)?_ZTV[0-9]+)(.+?) in section", symbol)
    if found is None or re.search(r" \+ [0-9]+$", found.group(1)):
        raise Damaged("it has no known type")
    return found.group(1)


# ---- printers --------------------------------------------------------------------------------------------------------------------------

class Text:
    def __init__(self, text):
        self._text = text

    def to_string(self):
        return self._text


def _string(address):
    """Of UTF-16, with its length before it."""
    length = _length(_int32(address + LENGTH_OFFSET), MOST_TEXT)
    first = address + LENGTH_OFFSET + 4
    limit = gdb.parameter("print elements") or length
    text = _bytes(first, 2 * min(length, limit)).decode("utf-16-le", "surrogatepass") if length else ""
    if length > limit:
        _bytes(first + 2 * length - 2, 2)                           # the rest is not read, but has to be there
    return Text('"' + _escaped(text) + '"' + ("..." if length > limit else ""))


ESCAPES = {'"': '\\"', "\\": "\\\\", "\n": "\\n", "\r": "\\r", "\t": "\\t", "\0": "\\0"}


def _escaped(text):
    """As C# would have it in its source. Nothing is left that a terminal obeys, or that GDB cannot write."""
    charset = getattr(gdb, "host_charset", lambda: "ascii")()
    written = []
    for each in text:
        if each in ESCAPES:
            written.append(ESCAPES[each])
        elif each.isprintable() and _fits(each, charset):
            written.append(each)
        else:
            written.append("\\u%04x" % ord(each) if ord(each) < 0x10000 else "\\U%08x" % ord(each))
    return "".join(written)


def _fits(character, charset):
    try:
        character.encode(charset)
        return True
    except (UnicodeError, LookupError):
        return False


class Elements:
    """Several of one type, one after the other."""

    def __init__(self, name, length, element, address):
        self._title = "%s, %d element%s" % (name, length, "" if length == 1 else "s")
        self._element = element
        self._first = address
        self._shown = _shown(length)
        if length:
            _bytes(address, 1)
            _bytes(address + length * element.sizeof - 1, 1)

    def to_string(self):
        return self._title

    def children(self):
        for i in range(self._shown):
            yield "[%d]" % i, _at(self._first + i * self._element.sizeof, self._element)

    def display_hint(self):
        return "array"


def _array(address, kind, most=None, name=None):
    length = _length(_int32(address + LENGTH_OFFSET))
    if most is not None:
        length = _length(most, length)
    data = next(field for field in kind.fields() if field.name == "m_Data")
    return Elements(name or readable(kind.name), length, data.type.target(), address + data.bitpos // 8)


def _list(value, kind):
    items = value["_items"]
    return _array(_address(items), items.type.target(), value["_size"], readable(kind.name))


def _span(value, kind):
    reference = value["_reference"]
    return Elements(readable(kind.name), _length(value["_length"]), reference.type.target(), _address(reference))


class Dictionary:
    def __init__(self, value, kind):
        entries = value["_entries"]
        self._name = readable(kind.name)
        self._used = _length(value["_count"])
        self._free = _length(value["_freeCount"], self._used)
        self._address = _address(entries)
        if self._used and not self._address:
            raise Damaged("it has no entries")
        if self._used:
            length = _length(_int32(self._address + LENGTH_OFFSET))
            _length(self._used, length)
            data = next(field for field in entries.type.target().fields() if field.name == "m_Data")
            self._entry = data.type.target()
            self._address += data.bitpos // 8
            _bytes(self._address + self._used * self._entry.sizeof - 1, 1)

    def to_string(self):
        count = self._used - self._free
        return "%s, %d element%s" % (self._name, count, "" if count == 1 else "s")

    def children(self):
        shown = 0
        for i in range(self._used):
            entry = _at(self._address + i * self._entry.sizeof, self._entry)
            if int(entry["Next"]) < -1:
                continue                                            # free: -1 ends a chain, and less leads on to the next free one
            if shown == _shown(self._used):
                return
            yield "key %d" % shown, entry["Key"]
            yield "value %d" % shown, entry["Value"]
            shown += 1

    def display_hint(self):
        return "map"


class Fields:
    """An object of a type that is not special, with what it inherits."""

    def __init__(self, value, kind, address):
        self._value = value
        self._kind = kind
        self._title = readable(kind.name) + (" at 0x%x" % address if address is not None else "")

    def to_string(self):
        return self._title

    def children(self):
        yield from self._of(self._kind)

    def _of(self, kind):
        for field in kind.fields():
            if field.is_base_class:
                yield from self._of(field.type)
            elif field.name and field.name != "m_pEEType" and hasattr(field, "bitpos"):
                backing = re.match(r"<(.+)>k__BackingField$", field.name)
                yield backing.group(1) if backing else field.name, self._value[field]


class Enum:
    def __init__(self, value, kind):
        name = readable(kind.name)
        number = int(value)
        values = [(field.enumval, field.name) for field in kind.fields()]
        named = [each for at, each in values if at == number]
        rest, parts = number, []
        if not named and number > 0:
            for at, each in values:
                if at > 0 and at & (at - 1) == 0 and rest & at:
                    parts.append(name + "." + each)
                    rest &= ~at
        self._text = name + "." + named[0] if named else " | ".join(parts) if parts and not rest else str(number)

    def to_string(self):
        return self._text


def _object(address, declared):
    """What is at a reference. What it was declared as may be less than what it is."""
    if address == 0:
        return Text("null")
    name = declared.name
    if name != "String" and not name.startswith(ARRAY):
        real = _real_type(address)
        boxed = real.startswith(BOXED)
        try:
            kind = gdb.lookup_type(real[len(BOXED):] if boxed else real)
        except gdb.error:
            # Without a description of its own, as a type that the compiler shares or that has no fields.
            kind, boxed = declared, False
            if name in ("Object", "System___Canon"):
                return Text("%s at 0x%x" % (readable(real), address))
        if boxed:
            name = kind.name
            if name in INTEGERS:
                kind = gdb.selected_inferior().architecture().integer_type(*INTEGERS[name])
            elif name in OTHERS:
                kind = gdb.lookup_type(OTHERS[name])
            return Box(readable(name), _at(address + LENGTH_OFFSET, kind))
        declared = kind
    return _value(_at(address, declared), declared, address)


class Box:
    def __init__(self, name, value):
        self._name = name
        self._value = value

    def to_string(self):
        return "boxed " + self._name

    def children(self):
        yield "value", self._value


def _value(value, kind, address=None):
    name = kind.name or ""
    if name == "String":
        return _string(_address(value))
    if name.startswith(ARRAY):
        return _array(_address(value), kind)
    if name.startswith(LIST) and not name.startswith(LIST[:-1] + "_"):
        return _list(value, kind)
    if name.startswith(DICTIONARY):
        return Dictionary(value, kind)
    if name.startswith(SPANS):
        return _span(value, kind)
    if name.startswith(NULLABLE):
        return Inner(value["value"]) if bool(value["hasValue"]) else Text("null")
    return Fields(value, kind, address)


class Inner:
    """A value that stands for the one that it is in."""

    def __init__(self, value):
        self._value = value

    def to_string(self):
        return self._value


def _is_object(kind):
    """Whether it is a class of C#: those begin with a method table, and come from System.Object."""
    while kind.code == gdb.TYPE_CODE_STRUCT:
        if kind.name == "Object":
            return True
        bases = [field for field in kind.fields() if field.is_base_class]
        if not bases:
            return False
        kind = bases[0].type
    return False


def lookup(value):
    kind = value.type.strip_typedefs()
    if kind.code == gdb.TYPE_CODE_ENUM and kind.name:
        return Enum(value, kind)
    is_reference = kind.code in (gdb.TYPE_CODE_REF, gdb.TYPE_CODE_RVALUE_REF)
    target = kind.target().strip_typedefs() if is_reference else kind
    if target.code != gdb.TYPE_CODE_STRUCT or not target.name:
        return None
    try:
        if _is_object(target):
            address = _address(value)
            return _object(address, target) if address is not None else None
        # `ref` and `in` parameters of a struct are references as well.
        return _value(value.referenced_value() if is_reference else value, target)
    except Damaged as reason:
        return Text("<damaged: %s>" % reason)
    except gdb.MemoryError:
        return Text("<damaged: part of it cannot be read>")


class Names:
    """For `whatis` and `ptype`."""

    name = "dotOS"
    enabled = True

    def instantiate(self):
        return self

    def recognize(self, kind):
        name = kind.name
        if not name or kind.code not in (gdb.TYPE_CODE_STRUCT, gdb.TYPE_CODE_ENUM):
            return None
        short = readable(name)
        return short if short != name else None


def register():
    lookup.name = "dotOS"
    lookup.enabled = True
    gdb.printing.register_pretty_printer(None, lookup, replace=True)
    gdb.type_printers[:] = [each for each in gdb.type_printers if getattr(each, "name", None) != Names.name]
    gdb.types.register_type_printer(None, Names())
    # Objects point at each other, in circles too. Whoever chose a depth keeps it.
    if gdb.parameter("print max-depth") == GDB_DEPTH:
        gdb.execute("set print max-depth %d" % DEPTH)


register()
