"""A small IDA in memory: the modules the plugin imports, with one program. Nothing here says that the real IDA behaves
the same way: it checks the logic of the plugin, not the API of Hex-Rays."""
import queue
import sys
import threading
import types

BADADDR = 0xFFFFFFFFFFFFFFFF
BASE = 0x140000000
F1, F2, CALLER = BASE + 0x1A2B, BASE + 0x1C00, BASE + 0x2000


class DB:
    """The database: everything that survives a decompilation."""

    def __init__(self, version="9.5", decompiler=True):
        self.version, self.decompiler = version, decompiler
        self.names = {F1: "sub_140001A2B", F2: "check_crc", CALLER: "main"}
        self.lvars = [["a1", False], ["a2", False], ["v3", False], ["result", True]]
        self.func_cmt = {}
        self.cmt = {}
        self.user_cmts = {}      # (ea, itp) -> text
        self.undo = []
        self.sync = queue.Queue()
        self.widgets = {}
        self.warnings = []
        self.actions = {}


# statement: text, address, places where a comment has a line
STATEMENTS = [
    ("__int64 __fastcall {f}(char *{0}, unsigned int {1})", None, ()),
    ("{{", None, ()),
    ("  int {2}; // [rsp+20h]", None, ()),
    ("  if ( {1} < 4 || *(_DWORD *){0} != 0x31434D43 )", 0x10, (75,)),   # only ITP_BLOCK1
    ("    return 0;", 0x20, (69,)),
    ("  {2} = *((_DWORD *){0} + 1);", 0x30, (69,)),
    ("  {3} = check_crc({0} + 8, {2});", 0x40, (69,)),
    ("  return {3};", 0x50, (69,)),
    ("}}", None, ()),
]


class Item:
    op = 80

    def __init__(self, ea):
        self.ea = ea

    def is_expr(self):
        return False


class CFunc:
    def __init__(self, db, ea):
        self.db, self.ea = db, ea
        self.cmts = {k: v for k, v in db.user_cmts.items()}
        self.items, self.lines = [], None

    @property
    def treeitems(self):
        return self.items      # empty until the text is printed, as in IDA

    def get_pseudocode(self):
        if self.lines is None:
            names = [n for n, _ in self.db.lvars]
            self.lines, self.items = [], []
            for text, off, places in STATEMENTS:
                line = text.format(*names, f=self.db.names[self.ea])
                for place in places:
                    if (self.ea + off, place) in self.cmts:
                        line += " // " + self.cmts[(self.ea + off, place)]
                self.lines.append(types.SimpleNamespace(line="\x01\x02" + line))
                if off is not None:
                    self.items.append(Item(self.ea + off))
        return self.lines

    def find_item_coords(self, item):
        for i, (_, off, _p) in enumerate(STATEMENTS):
            if off is not None and self.ea + off == item.ea:
                return 0, i
        return None, None

    def get_lvars(self):
        return [types.SimpleNamespace(name=n, has_user_name=u) for n, u in self.db.lvars]

    def refresh_func_ctext(self):
        self.lines = None

    def _orphans(self):
        good = {(self.ea + off, p) for _, off, places in STATEMENTS if off is not None for p in places}
        return [k for k in self.cmts if k not in good]

    def has_orphan_cmts(self):
        return bool(self._orphans())

    def del_orphan_cmts(self):
        for k in self._orphans():
            del self.cmts[k]

    def get_user_cmt(self, loc, rt):
        return self.cmts.get((loc.ea, loc.itp))

    def set_user_cmt(self, loc, text):
        if text:
            self.cmts[(loc.ea, loc.itp)] = text
        else:
            self.cmts.pop((loc.ea, loc.itp), None)

    def save_user_cmts(self):
        self.db.user_cmts = dict(self.cmts)


def install(db):
    def module(name, **values):
        m = types.ModuleType(name)
        m.__dict__.update(values)
        sys.modules[name] = m
        return m

    func = lambda ea: next((types.SimpleNamespace(start_ea=s) for s in (F1, F2, CALLER) if s <= ea < s + 0x100), None)

    def set_name(ea, name, flags=0):
        if name and (name.lower().startswith("sub_") or name in db.names.values()):
            return False
        db.names[ea] = name or "sub_%X" % ea
        return True

    def rename_lvar(ea, old, new):
        for v in db.lvars:
            if v[0] == old:
                v[:] = [new, True]
                return True
        return False

    def put(table, key, text):
        table.pop(key, None)
        if text:
            table[key] = text
        return True

    module("ida_bytes", get_cmt=lambda ea, r: db.cmt.get(ea), set_cmt=lambda ea, t, r: put(db.cmt, ea, t))
    funcs = module("ida_funcs", get_func=func, get_func_name=lambda ea: db.names.get(ea))
    if db.version >= "9.4":
        funcs.get_func_cmt_ea = lambda ea, r: db.func_cmt.get(ea)
        funcs.set_func_cmt_ea = lambda ea, t, r: put(db.func_cmt, ea, t)
    else:
        funcs.get_func_cmt = lambda f, r: db.func_cmt.get(f.start_ea)
        funcs.set_func_cmt = lambda f, t, r: put(db.func_cmt, f.start_ea, t)
    module("ida_ida", inf_get_procname=lambda: "metapc", inf_is_64bit=lambda: True, inf_is_32bit_exactly=lambda: False,
           inf_get_filetype=lambda: 11, f_PE=11, f_ELF=18, f_MACHO=25)
    module("ida_lines", tag_remove=lambda s: s.replace("\x01\x02", ""), generate_disasm_line=lambda ea, f: "\x01\x02mov     eax, [rcx+%Xh]" % (ea & 0xFF))
    module("ida_name", SN_NOWARN=0x100, set_name=set_name, get_name=lambda ea: db.names.get(ea, ""),
           get_name_ea=lambda frm, name: next((ea for ea, n in db.names.items() if n == name), BADADDR))
    module("ida_nalt", retrieve_input_file_sha256=lambda: bytes(range(32)), retrieve_input_file_md5=lambda: bytes(16), get_root_filename=lambda: "sample.exe",
           get_input_file_path=lambda: "C:\\lab\\sample.exe", retrieve_input_file_size=lambda: 4096, get_imagebase=lambda: BASE)
    module("ida_typeinf", idc_get_type=lambda ea: "__int64 __fastcall(char *a1, unsigned int a2)")
    module("ida_undo", create_undo_point=lambda a, b: db.undo.append(a) or True)
    module("idaapi", BADADDR=BADADDR, fl_CN=17, fl_CF=16, IWID_ALL=0xFFFFFFFF, request_refresh=lambda m: None,
           get_file_type_name=lambda: "Portable executable for AMD64 (PE)")
    module("idautils", FuncItems=lambda ea: [ea + 0x10 * i for i in range(1, 6)], CodeRefsTo=lambda ea, f: [CALLER + 4] if ea == F1 else [],
           XrefsFrom=lambda ea, f: [types.SimpleNamespace(to=F2, type=17)] if ea == F1 + 0x40 else [])

    class DecompilationFailure(Exception):
        pass

    def decompile(ea):
        if ea != F1:
            raise DecompilationFailure()
        return CFunc(db, ea)

    module("ida_hexrays", init_hexrays_plugin=lambda: db.decompiler, decompile=decompile, DecompilationFailure=DecompilationFailure, cit_block=70,
           rename_lvar=rename_lvar, mark_cfunc_dirty=lambda ea: True, treeloc_t=lambda: types.SimpleNamespace(ea=0, itp=0), RETRIEVE_ALWAYS=1,
           ITP_SEMI=69, ITP_CURLY1=70, ITP_BRACE2=73, ITP_COLON=74, ITP_BLOCK1=75, ITP_ELSE=66)

    class PluginForm:
        WOPN_PERSIST, WOPN_DP_RIGHT = 64, 0x20000

        def Show(self, title, options=0):
            from qt import QtWidgets
            self.title = title
            db.widgets[title] = QtWidgets.QWidget()
            self.OnCreate(self)

        def FormToPyQtWidget(self, form):
            return db.widgets[self.title]

        def Close(self, options):
            self.OnClose(self)
            db.widgets.pop(self.title).close()

    class Hooks:
        def hook(self):
            db.hooked = self

        def unhook(self):
            db.hooked = None

    class Handler:
        def __init__(self):
            pass

    main = threading.current_thread()

    def execute_sync(fn, flags):
        if threading.current_thread() is main:
            return fn()
        done = threading.Event()
        db.sync.put((fn, done))
        done.wait(10)
        return 1

    module("ida_kernwin", PluginForm=PluginForm, UI_Hooks=Hooks, action_handler_t=Handler, get_kernel_version=lambda: db.version, MFF_FAST=0, is_idaq=lambda: True,
           warning=db.warnings.append, activate_widget=lambda w, f: None, find_widget=lambda t: db.widgets.get(t), get_screen_ea=lambda: F1 + 4,
           execute_sync=execute_sync, BWN_DISASM=27, BWN_PSEUDOCODE=46, AST_ENABLE_FOR_WIDGET=1, AST_DISABLE_FOR_WIDGET=2,
           get_widget_type=lambda w: w, attach_action_to_popup=lambda w, p, a, path: p.append(a),
           action_desc_t=lambda *a: a, register_action=lambda d: db.actions.__setitem__(d[0], d) or True, unregister_action=lambda n: bool(db.actions.pop(n, None)))
    module("ida_idaapi", plugin_t=object, plugmod_t=Handler, PLUGIN_MULTI=0x100)


def pump(db):
    while True:
        try:
            fn, done = db.sync.get_nowait()
        except queue.Empty:
            return
        fn()
        done.set()
