"""Reads a function of the IDA database, applies the changes the user has checked, and takes them back.

Everything here runs in the main thread of IDA.
"""
import ida_bytes
import ida_funcs
import ida_ida
import ida_lines
import ida_name
import ida_nalt
import ida_typeinf
import ida_undo
import idaapi
import idautils

from . import core

try:
    import ida_hexrays
except ImportError:
    ida_hexrays = None


def _decompile(ea):
    if ida_hexrays is None or not ida_hexrays.init_hexrays_plugin():
        return None
    try:
        return ida_hexrays.decompile(ea)
    except ida_hexrays.DecompilationFailure:
        return None


def _function_comment(func):
    if hasattr(ida_funcs, "get_func_cmt_ea"):   # IDA 9.4 and later
        return ida_funcs.get_func_cmt_ea(func.start_ea, False) or ""
    return ida_funcs.get_func_cmt(func, False) or ""


def _set_function_comment(func, text):
    if hasattr(ida_funcs, "set_func_cmt_ea"):
        return ida_funcs.set_func_cmt_ea(func.start_ea, text, False)
    return ida_funcs.set_func_cmt(func, text, False)


def _line_addresses(cfunc):
    """Line of the pseudocode -> address of the statement written there."""
    lines = {}
    for item in cfunc.treeitems:
        if item.is_expr() or item.op == ida_hexrays.cit_block or item.ea == idaapi.BADADDR:
            continue
        try:
            place = cfunc.find_item_coords(item)
        except Exception:   # an item that is not printed
            continue
        if place and place[1] is not None and place[1] >= 0:
            lines.setdefault(place[1], item.ea)
    return lines


def _names(eas):
    names = []
    for ea in eas:
        func = ida_funcs.get_func(ea)
        name = ida_funcs.get_func_name(func.start_ea) if func else ida_name.get_name(ea)
        if name and name not in names:
            names.append(name)
    return names


def read_function(ea):
    """core.Function around this address, or None."""
    func = ida_funcs.get_func(ea)
    if func is None:
        return None
    start = func.start_ea
    cfunc = _decompile(start)
    variables, user_named = [], []
    if cfunc is not None:
        printed = [ida_lines.tag_remove(line.line) for line in cfunc.get_pseudocode()]   # first: fills treeitems
        addresses = _line_addresses(cfunc)
        lines = [(text, addresses.get(i)) for i, text in enumerate(printed)]
        for v in cfunc.get_lvars():
            if v.name:
                variables.append(v.name)
                if v.has_user_name:
                    user_named.append(v.name)
    else:
        lines = [(ida_lines.tag_remove(ida_lines.generate_disasm_line(a, 0) or ""), a) for a in idautils.FuncItems(start)]
    callees = {x.to for a in idautils.FuncItems(start) for x in idautils.XrefsFrom(a, 0)
               if x.type in (idaapi.fl_CN, idaapi.fl_CF)}
    return core.Function(
        start, ida_funcs.get_func_name(start) or "sub_%X" % start, lines, variables, user_named,
        prototype=ida_typeinf.idc_get_type(start) or "",
        target="%s, %d-bit, %s" % (ida_ida.inf_get_procname(), 64 if ida_ida.inf_is_64bit() else 32 if ida_ida.inf_is_32bit_exactly() else 16,
                                   idaapi.get_file_type_name()),
        callers=_names(idautils.CodeRefsTo(start, 0)),
        callees=_names(sorted(callees)), decompiled=cfunc is not None, summary=_function_comment(func))


def file_info():
    """This binary, as the analysis project of the app writes it. None when IDA no longer knows its hash."""
    sha256 = ida_nalt.retrieve_input_file_sha256()
    if not sha256:
        return None
    md5 = ida_nalt.retrieve_input_file_md5()
    kind = {ida_ida.f_PE: "pe", ida_ida.f_ELF: "elf", ida_ida.f_MACHO: "macho"}.get(ida_ida.inf_get_filetype(), "raw")
    bits = ida_ida.inf_is_64bit()
    processor = ida_ida.inf_get_procname().lower()
    arch = {"metapc": "x64" if bits else "x86", "arm": "arm64" if bits else "arm"}.get(processor, processor)
    return {"sha256": sha256.hex(), "md5": md5.hex() if md5 else "", "name": ida_nalt.get_root_filename() or "", "path": ida_nalt.get_input_file_path() or "",
            "size": ida_nalt.retrieve_input_file_size(), "kind": kind, "arch": arch, "imageBase": "0x%x" % ida_nalt.get_imagebase()}


# ---------------------------------------------------------------- comments

def _comment_places():
    names = ("ITP_SEMI", "ITP_BLOCK1", "ITP_CURLY1", "ITP_BRACE2", "ITP_ELSE", "ITP_COLON")
    return [getattr(ida_hexrays, n) for n in names if hasattr(ida_hexrays, n)]


def _set_pseudocode_comment(cfunc, ea, text):
    """Comment at the end of the line of this address. Returns (place, previous text), or None if the decompiler has no such place."""
    if cfunc.has_orphan_cmts():   # comments of the user without a line: looking for a place would delete them
        return None
    place = ida_hexrays.treeloc_t()
    place.ea = ea
    for itp in _comment_places():
        place.itp = itp
        before = cfunc.get_user_cmt(place, ida_hexrays.RETRIEVE_ALWAYS) or ""
        cfunc.set_user_cmt(place, "%s\n%s" % (before, text) if before else text)
        cfunc.refresh_func_ctext()
        cfunc.get_pseudocode()       # prints the text again: this is what tells which comments have a line
        if not cfunc.has_orphan_cmts():
            cfunc.save_user_cmts()
            return itp, before
        cfunc.set_user_cmt(place, before)   # "" removes it
        cfunc.del_orphan_cmts()
    return None


class Applied:
    """What has been changed, to take it back."""

    def __init__(self, function):
        self.function = function
        self.done = []       # [(change, detail)]
        self.failed = []     # [(change, key of the reason)]


def _local_names(ea):
    cfunc = _decompile(ea)
    return [v.name for v in cfunc.get_lvars()] if cfunc is not None else []


def _apply(change, ea, function):
    """(detail for the undo, None) or (None, key of the reason)"""
    if change.kind == "function":
        if not core.valid_name(change.new):
            return None, "bad.name"
        if ida_funcs.get_func_name(ea) != change.old:
            return None, "bad.changed"
        if ida_name.get_name_ea(idaapi.BADADDR, change.new) != idaapi.BADADDR:
            return None, "bad.taken"
        return (change.old, None) if ida_name.set_name(ea, change.new, ida_name.SN_NOWARN) else (None, "bad.refused")
    if change.kind == "variable":
        names = _local_names(ea)
        if not core.valid_name(change.new):
            return None, "bad.name"
        if change.old not in names:
            return None, "bad.changed"
        if change.new in names:
            return None, "bad.taken"
        return (change.old, None) if ida_hexrays.rename_lvar(ea, change.old, change.new) else (None, "bad.refused")
    text = core.clean(change.new)
    if not text:
        return None, "bad.name"
    if change.kind == "summary":
        func = ida_funcs.get_func(ea)
        before = _function_comment(func)
        if before != function.summary:
            return None, "bad.changed"
        after = "%s\n%s" % (before, text) if before else text   # what the user wrote stays
        return ((before, after), None) if _set_function_comment(func, after) else (None, "bad.refused")
    cfunc = _decompile(ea) if function.decompiled else None
    if cfunc is not None:
        put = _set_pseudocode_comment(cfunc, change.address, text)
        if put:
            itp, before = put
            return ("pseudocode", itp, before, "%s\n%s" % (before, text) if before else text), None
    before = ida_bytes.get_cmt(change.address, False) or ""
    after = "%s\n%s" % (before, text) if before else text
    return (("disassembly", 0, before, after), None) if ida_bytes.set_cmt(change.address, after, False) else (None, "bad.refused")


def apply(function, changes):
    """Applies the changes one by one. Ctrl+Z in IDA also takes them all back at once."""
    ea, applied = function.address, Applied(function)
    ida_undo.create_undo_point("camra:apply", "CAMRA")
    for change in changes:
        detail, reason = _apply(change, ea, function)
        if reason:
            applied.failed.append((change, reason))
        else:
            applied.done.append((change, detail))
    refresh(ea)
    return applied


def _revert(change, detail, ea):
    if change.kind == "function":
        # sub_… is not a name IDA stores: an empty name gives it back
        old = "" if core.TOOL_NAME.match(detail) else detail
        return ida_funcs.get_func_name(ea) == change.new and ida_name.set_name(ea, old, ida_name.SN_NOWARN)
    if change.kind == "variable":
        return change.new in _local_names(ea) and ida_hexrays.rename_lvar(ea, change.new, detail)
    if change.kind == "summary":
        func, (before, after) = ida_funcs.get_func(ea), detail
        return _function_comment(func) == after and _set_function_comment(func, before)
    where, itp, before, after = detail
    if where == "disassembly":
        return (ida_bytes.get_cmt(change.address, False) or "") == after and ida_bytes.set_cmt(change.address, before, False)
    cfunc = _decompile(ea)
    if cfunc is None:
        return False
    place = ida_hexrays.treeloc_t()
    place.ea, place.itp = change.address, itp
    if (cfunc.get_user_cmt(place, ida_hexrays.RETRIEVE_ALWAYS) or "") != after:
        return False
    cfunc.set_user_cmt(place, before)
    cfunc.save_user_cmts()
    return True


def revert(applied):
    """Takes back what is still as CAMRA left it; what the user changed since is not touched. Returns the number of changes."""
    ea = applied.function.address
    if ida_funcs.get_func(ea) is None:
        return 0
    ida_undo.create_undo_point("camra:undo", "CAMRA undo")
    n = sum(1 for change, detail in reversed(applied.done) if _revert(change, detail, ea))
    refresh(ea)
    return n


def refresh(ea):
    if ida_hexrays is not None and ida_hexrays.init_hexrays_plugin():
        ida_hexrays.mark_cfunc_dirty(ea)
    idaapi.request_refresh(idaapi.IWID_ALL)
