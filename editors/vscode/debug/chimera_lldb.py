"""LLDB formatters for Chimera programs: strings as text, lists and maps by length with their
elements, and optionals as their value or null. Load them with:

    command script import /path/to/chimera_lldb.py
"""

import lldb


def _object(value):
    """The object a Chimera reference points to, or None for a null reference."""
    pointer = value.GetNonSyntheticValue()
    if pointer.GetValueAsUnsigned(0) == 0:
        return None
    return pointer.Dereference()


def string_summary(value, internal_dict):
    target = _object(value)
    if target is None:
        return "null"
    length = target.GetChildMemberWithName("byteLength").GetValueAsUnsigned(0)
    if length == 0:
        return '""'
    address = target.GetChildMemberWithName("text").GetLoadAddress()
    error = lldb.SBError()
    shown = min(length, 4096)
    data = value.GetProcess().ReadMemory(address, shown, error)
    if not error.Success():
        return "<unreadable>"
    text = data.decode("utf-8", errors="replace")
    return '"' + text.replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n") + ('"' if shown == length else '"...')


class ListChildren:
    """A list's elements as its children, [0] to [length - 1]."""

    def __init__(self, value, internal_dict):
        self.value = value
        self.update()

    def update(self):
        self.length = 0
        self.elements = None
        target = _object(self.value)
        if target is None:
            return False
        self.length = min(target.GetChildMemberWithName("length").GetValueAsUnsigned(0), 10000)
        self.elements = target.GetChildMemberWithName("elements")
        self.element_type = self.elements.GetType().GetPointeeType()
        return False

    def num_children(self):
        return self.length

    def get_child_index(self, name):
        try:
            return int(name.lstrip("[").rstrip("]"))
        except ValueError:
            return -1

    def get_child_at_index(self, index):
        if self.elements is None or index < 0 or index >= self.length:
            return None
        address = self.elements.GetValueAsUnsigned(0) + index * self.element_type.GetByteSize()
        return self.value.CreateValueFromAddress("[%d]" % index, address, self.element_type)

    def has_children(self):
        return True


def list_summary(value, internal_dict):
    target = _object(value)
    if target is None:
        return "null"
    return "length = %d" % target.GetChildMemberWithName("length").GetValueAsUnsigned(0)


def optional_summary(value, internal_dict):
    plain = value.GetNonSyntheticValue()
    present = plain.GetChildMemberWithName("present")
    if not present.IsValid():
        # An optional string, list, map, set or object is its pointer, null for none.
        if plain.GetValueAsUnsigned(0) == 0:
            return "null"
        inner = plain.Cast(plain.GetType().GetTypedefedType())
        return inner.GetSummary() or inner.GetValue() or ""
    if not present.GetValueAsUnsigned(0):
        return "null"
    inner = plain.GetChildMemberWithName("value")
    return inner.GetSummary() or inner.GetValue() or ""


def __lldb_init_module(debugger, internal_dict):
    module = __name__
    debugger.HandleCommand('type summary add -w chimera -F %s.string_summary "string"' % module)
    debugger.HandleCommand('type summary add -w chimera -F %s.list_summary -x "\\[\\]$"' % module)
    debugger.HandleCommand('type synthetic add -w chimera -l %s.ListChildren -x "\\[\\]$"' % module)
    debugger.HandleCommand('type summary add -w chimera -F %s.list_summary -x "^(Map|Set)<"' % module)
    debugger.HandleCommand('type summary add -w chimera -F %s.optional_summary -x "\\?$"' % module)
    debugger.HandleCommand("type category enable chimera")
