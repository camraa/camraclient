"""python -m unittest discover reverse/ida/tests, with PySide6 (or CAMRA_TEST_IDA=9.1 and PyQt5)."""
import copy
import json
import os
import sys
import tempfile
import time
import unittest
import unittest.mock

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [HERE, os.path.dirname(HERE)]

import fake_ida  # noqa: E402
from mock_api import ANSWER, Mock  # noqa: E402
from qt import QtCore, QtWidgets  # noqa: E402

VERSION = os.environ.get("CAMRA_TEST_IDA", "9.5")
F1 = fake_ida.F1
FULL = {**ANSWER,
        "variables": [{"old": "a1", "new": "packet", "why": "start of the buffer"}, {"old": "a2", "new": "length", "why": "compared with 4"},
                      {"old": "v3", "new": "content_size", "why": "read at offset 4"}, {"old": "result", "new": "crc_ok", "why": "result of check_crc"}],
        "comments": [{"line": 4, "text": "0x31434D43 is \"CMC1\", the signature of the packet"}, {"line": 7, "text": "the content starts after the 8 bytes of the header"}]}


APP = QtWidgets.QApplication([])


def load(file):
    with open(file, encoding="utf-8") as f:
        return json.load(f)


def names(db):
    return [n for n, _ in db.lvars]


class Base(unittest.TestCase):
    decompiler = True

    def setUp(self):
        self.app = APP
        self.home = tempfile.TemporaryDirectory()
        os.environ.update(CAMRA_HOME=self.home.name, LANG="en_US.UTF-8", LC_ALL="en_US.UTF-8")
        self.mock = Mock()
        self.mock.answer = copy.deepcopy(FULL)
        self.db = fake_ida.DB(VERSION, self.decompiler)
        for name in [m for m in sys.modules if m.startswith("camra_")]:
            del sys.modules[name]
        fake_ida.install(self.db)
        import camra_plugin
        from camra_reverse import core, database
        self.core, self.database = core, database
        core.Store().set(site=self.mock.url, api=self.mock.url + "/v1", key="sk-test")
        self.mod = camra_plugin.PLUGIN_ENTRY().init()
        self.view = self.mod.view

    def tearDown(self):
        self.view.close()
        self.wait(lambda: True)
        self.mock.close()
        self.home.cleanup()

    def wait(self, until, seconds=10):
        end = time.monotonic() + seconds
        while True:
            fake_ida.pump(self.db)
            self.app.processEvents()
            if until():
                return
            self.assertLess(time.monotonic(), end, "timeout: " + (self.view.status.text() if self.view.widget else ""))
            time.sleep(0.01)

    def analyze(self):
        self.mod.run(0)
        self.view.go.click()
        self.wait(lambda: self.view.job is None)

    def chats(self):
        return [r for r in self.mock.requests if r[0].endswith("/chat/completions")]


class Panel(Base):
    def test_analyse_apply_undo(self):
        self.mod.run(0)
        self.assertEqual(self.chats(), [], "opening the window must not call the model")
        self.view.question.setText("Is this a parser?")
        self.view.go.click()
        self.wait(lambda: self.view.job is None)
        self.assertEqual(len(self.chats()), 1)
        prompt = self.chats()[0][1]["messages"][1]["content"]
        self.assertIn("4:   if ( a2 < 4", prompt)
        self.assertIn("Called by: main", prompt)
        self.assertIn("Calls: check_crc", prompt)
        self.assertIn("Is this a parser?", prompt)
        self.assertIn("146\u202f724", self.view.status.text())
        self.assertIn("<b>The meaning", self.view.text.toPlainText())
        self.assertEqual(self.db.names[F1], "sub_140001A2B", "nothing may change before Apply")
        table = self.view.table
        self.assertEqual(table.rowCount(), 8)
        checked = {table.item(i, 2).text(): table.item(i, 0).checkState() == QtCore.Qt.CheckState.Checked for i in range(8)}
        self.assertFalse(checked["crc_ok"], "a name chosen by the user is not replaced by default")
        self.assertTrue(checked["check_packet"])
        row = [table.item(i, 2).text() for i in range(8)].index("content_size")
        table.item(row, 2).setText("body_size")
        self.view.apply_button.click()
        self.assertEqual(self.db.names[F1], "check_packet")
        self.assertEqual(names(self.db), ["packet", "length", "body_size", "result"])
        self.assertEqual(self.db.user_cmts, {(F1 + 0x10, 75): FULL["comments"][0]["text"], (F1 + 0x40, 69): FULL["comments"][1]["text"]})
        self.assertEqual(self.db.func_cmt[F1], FULL["summary"])
        self.assertEqual(self.db.undo, ["camra:apply"])
        file = os.path.join(self.home.name, ".config", "camra", "analyses", bytes(range(32)).hex() + ".json")
        project = load(file)
        entry = project["functions"][0]
        self.assertEqual((entry["rva"], entry["name"], entry["original"], entry["by"], entry["comment"]), ("0x1a2b", "check_packet", "sub_140001A2B", "ida", FULL["summary"]))
        self.assertEqual((project["files"][0]["kind"], project["files"][0]["arch"], project["files"][0]["imageBase"]), ("pe", "x64", "0x140000000"))
        self.assertFalse(os.path.exists(file + ".lock"))
        self.assertFalse(self.view.apply_button.isEnabled())
        self.view.undo_button.click()
        self.assertEqual(self.db.names[F1], "sub_140001A2B")
        self.assertEqual(names(self.db), ["a1", "a2", "v3", "result"])
        self.assertEqual((self.db.user_cmts, self.db.func_cmt), ({}, {}))
        self.assertEqual(load(file)["functions"], [])
        self.assertTrue(self.view.apply_button.isEnabled(), "the proposals are still there, already paid")
        self.assertEqual(len(self.chats()), 1)

    def test_existing_comments_stay(self):
        self.db.user_cmts = {(F1 + 0x40, 69): "mine"}
        self.db.func_cmt[F1] = "my note"
        self.analyze()
        self.view.apply_button.click()
        self.assertEqual(self.db.user_cmts[(F1 + 0x40, 69)], "mine\n" + FULL["comments"][1]["text"])
        self.assertEqual(self.db.func_cmt[F1], "my note\n" + FULL["summary"])
        self.view.undo_button.click()
        self.assertEqual((self.db.user_cmts, self.db.func_cmt), ({(F1 + 0x40, 69): "mine"}, {F1: "my note"}))

    def test_orphan_comments_of_the_user_are_not_deleted(self):
        self.db.user_cmts = {(F1 + 0x99, 69): "orphan"}
        self.analyze()
        self.view.apply_button.click()
        self.assertEqual(self.db.user_cmts, {(F1 + 0x99, 69): "orphan"})
        self.assertEqual(len(self.db.cmt), 2, "the comments go to the disassembly instead")

    def test_undo_leaves_what_the_user_changed_since(self):
        self.analyze()
        self.view.apply_button.click()
        self.db.names[F1] = "my_name"
        self.view.undo_button.click()
        self.assertEqual(self.db.names[F1], "my_name")
        self.assertEqual(names(self.db)[0], "a1")

    def test_changed_or_taken_names(self):
        self.mock.answer["name"] = "main"
        self.analyze()
        self.db.lvars[0][0] = "mine"
        self.view.apply_button.click()
        self.assertEqual(self.db.names[F1], "sub_140001A2B")
        self.assertIn("main (name already used)", self.view.status.text())
        self.assertIn("packet (changed since the analysis)", self.view.status.text())

    def test_text_answer_is_shown(self):
        self.mock.raw = "Sorry, <a href='x'>plain</a> text"
        self.analyze()
        self.assertEqual(self.view.text.toPlainText(), self.mock.raw)
        self.assertIn("no usable proposal", self.view.status.text())
        self.assertFalse(self.view.apply_button.isEnabled())

    def test_errors(self):
        self.mock.status = 402
        self.analyze()
        self.assertEqual(self.view.status.text(), "Not enough tokens")
        self.core.Store().set(key="sk-old")
        self.view.go.click()
        self.wait(lambda: self.view.job is None)
        self.assertIn("Sign in again", self.view.status.text())
        self.assertEqual(self.view.go.text(), "Sign in with camra.fr")

    def test_stop_then_close(self):
        self.mock.delay = 0.5
        self.mod.run(0)
        self.view.go.click()
        self.view.go.click()
        self.assertIn("Stopped", self.view.status.text())
        time.sleep(0.7)
        self.wait(lambda: True)
        self.assertEqual(self.view.results, {})
        self.view.go.click()
        self.view.form.Close(0)
        self.wait(lambda: self.view.job is None)
        self.assertEqual(len(self.view.results), 1, "closing the window does not lose a paid analysis")
        self.mod.run(0)
        self.assertEqual(self.view.table.rowCount(), 8)

    def test_sign_in(self):
        self.core.Store().set(key="")
        import webbrowser
        opened, webbrowser.open = [], lambda url: opened.append(url)
        self.mod.run(0)
        self.view.go.click()
        self.wait(lambda: "ABCD-EFGH" in self.view.status.text())
        self.wait(lambda: self.view.job is None)
        self.assertEqual((self.view.api.key, opened), ("sk-test", ["http://127.0.0.1:1/link"]))
        self.assertEqual(self.view.go.text(), "Analyse")
        if os.name != "nt":
            self.assertEqual(os.stat(self.core.Store().file).st_mode & 0o777, 0o600)

    def test_menu_and_no_function(self):
        import ida_kernwin
        popup = []
        self.db.hooked.finish_populating_widget_popup(ida_kernwin.BWN_PSEUDOCODE, popup)
        self.db.hooked.finish_populating_widget_popup(1, popup)
        self.assertEqual(popup, ["camra:analyze"])
        self.view.show(0x10)
        self.assertEqual(self.db.warnings, ["Place the cursor in a function first."])

    def test_a_name_of_the_user_in_the_app_is_kept(self):
        info = self.database.file_info()
        self.core.save_function(info, 0x1A2B, "x", "sub", "", "")
        file = os.path.join(self.home.name, ".config", "camra", "analyses", info["sha256"] + ".json")
        project = load(file)
        project["functions"][0].update(by="user", name="mine")
        project["unknown"] = 1
        with open(file, "w", encoding="utf-8") as f:
            json.dump(project, f)
        self.analyze()
        self.view.apply_button.click()
        project = load(file)
        self.assertEqual((project["functions"][0]["name"], project["functions"][0]["by"], project["unknown"]), ("mine", "user", 1))


class NoDecompiler(Base):
    decompiler = False

    def test_assembly(self):
        self.mock.answer["comments"] = [{"line": 1, "text": "reads the signature"}]
        self.analyze()
        self.assertIn("This is assembly code", self.chats()[0][1]["messages"][1]["content"])
        self.assertIn("the assembly was used", self.view.status.text())
        self.view.apply_button.click()
        self.assertEqual((self.db.names[F1], self.db.cmt), ("check_packet", {F1 + 0x10: "reads the signature"}))
        self.view.undo_button.click()
        self.assertEqual((self.db.names[F1], self.db.cmt, self.db.func_cmt), ("sub_140001A2B", {}, {}))


class Core(Base):
    def test_a_settings_file_in_use_is_written_a_moment_later(self):
        with tempfile.TemporaryDirectory() as d:
            tmp, file, real, tries = os.path.join(d, "a.tmp"), os.path.join(d, "a"), os.replace, []

            def busy(a, b):
                tries.append(a)
                if len(tries) < 3:
                    raise PermissionError(5, "Access is denied")
                real(a, b)
            open(tmp, "w").close()
            with unittest.mock.patch("os.replace", busy):
                self.core.replace(tmp, file)
            self.assertTrue(os.path.exists(file))

    def test_unsafe_answers(self):
        c = self.core
        f = c.Function(16, "sub_10", [("int x;", None), ("x = 1;", 0x14)], ["v1", "v2"])
        a = c.read_answer("```json\n" + json.dumps({
            "summary": "a\u202eb\x01\x02c\nd", "explanation": "ok", "name": "x; rm -rf",
            "variables": [{"old": "v1", "new": "while"}, {"old": "v1", "new": "size"}, {"old": "v2", "new": "size"}, {"old": "nope", "new": "z"}, "text"],
            "comments": [{"line": 1, "text": "no address"}, {"line": 2, "text": "y" * 999}, {"line": 99, "text": "far"}, {"line": True, "text": "bool"}]}) + "\n```", f)
        self.assertEqual([(x.kind, x.new[:4]) for x in a.changes], [("summary", "a b "), ("variable", "size"), ("comment", "yyyy")])
        self.assertEqual(len(a.changes[2].new), c.MAX_COMMENT)
        for bad in ("", "{", "{" * 5000, "[1]", '{"explanation": 1, "variables": 3, "comments": {}}'):
            c.read_answer(bad, f)

    def test_names(self):
        for good in ("byte_count", "off_start", "parse", "_x"):
            self.assertTrue(self.core.valid_name(good), good)
        for bad in ("sub_401000", "FUN_00101139", "a b", "1a", "int", "x\n", "é", "a" * 65, "loc_10"):
            self.assertFalse(self.core.valid_name(bad), bad)

    def test_code_cannot_close_its_block_and_long_functions(self):
        f = self.core.Function(1, "f", [("x" * 1000, 1)] * 100)
        self.assertEqual(f.sent, 59)
        m = self.core.messages(f, "", "fr")
        self.assertIn("in French", m[0]["content"])
        self.assertNotIn("{language}", m[0]["content"])
        self.assertIn("its end is missing", m[1]["content"])

    def test_texts(self):
        everything = json.loads(self.core._shared("l10n.json"))
        import re
        for lang, t in everything.items():
            self.assertEqual(set(t), set(everything["en"]), lang)
            for k in t:
                self.assertEqual(set(re.findall(r"{(\w+)}", t[k])), set(re.findall(r"{(\w+)}", everything["en"][k])), lang + " " + k)
        self.assertEqual([self.core.pick_language(x) for x in ("fr_FR.UTF-8", "French_France", "ja_JP", "zh_CN")], ["fr", "fr", "en", "zh"])


if __name__ == "__main__":
    unittest.main()
