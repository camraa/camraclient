"""CAMRA for IDA 9: right-click in a function, "Analyse with CAMRA…"."""
import os
import sys

import ida_idaapi
import ida_kernwin

_here = os.path.dirname(os.path.abspath(__file__))
if _here not in sys.path:
    sys.path.append(_here)

from camra_reverse import core, panel  # noqa: E402

ACTION = "camra:analyze"


class _Analyze(ida_kernwin.action_handler_t):
    def __init__(self, view):
        ida_kernwin.action_handler_t.__init__(self)
        self.view = view

    def activate(self, ctx):
        self.view.show(ctx.cur_ea)
        return 1

    def update(self, ctx):
        code = ctx.widget_type in (ida_kernwin.BWN_PSEUDOCODE, ida_kernwin.BWN_DISASM)
        return ida_kernwin.AST_ENABLE_FOR_WIDGET if code else ida_kernwin.AST_DISABLE_FOR_WIDGET


class _Popup(ida_kernwin.UI_Hooks):
    def finish_populating_widget_popup(self, widget, popup, ctx=None):
        if ida_kernwin.get_widget_type(widget) in (ida_kernwin.BWN_PSEUDOCODE, ida_kernwin.BWN_DISASM):
            ida_kernwin.attach_action_to_popup(widget, popup, ACTION, None)


class CamraMod(ida_idaapi.plugmod_t):
    """One per open database."""

    def __init__(self):
        ida_idaapi.plugmod_t.__init__(self)
        self.view = panel.Panel(core.Texts(core.Store().get("language")))
        ida_kernwin.unregister_action(ACTION)   # left by a plugin reloaded in the same IDA
        ida_kernwin.register_action(ida_kernwin.action_desc_t(ACTION, self.view.t("menu"), _Analyze(self.view), "Ctrl-Alt-Shift-C"))
        self.popup = _Popup()
        self.popup.hook()

    def run(self, arg):
        self.view.show(ida_kernwin.get_screen_ea())
        return True

    def __del__(self):
        self.popup.unhook()
        ida_kernwin.unregister_action(ACTION)
        self.view.close()


class CamraPlugin(ida_idaapi.plugin_t):
    flags = ida_idaapi.PLUGIN_MULTI
    comment = "Explain, rename and comment a function with CAMRA"
    help = "https://camra.fr"
    wanted_name = "CAMRA"
    wanted_hotkey = ""

    def init(self):
        if not ida_kernwin.is_idaq():   # no window (idat, idalib)
            return None
        return CamraMod()


def PLUGIN_ENTRY():
    return CamraPlugin()
