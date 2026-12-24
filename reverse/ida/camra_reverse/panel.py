"""The CAMRA window of IDA: what is sent, the explanation, the proposals to check, apply and undo."""
import platform
import threading
import time
import webbrowser

import ida_kernwin

from . import core, database

if tuple(int(n) for n in ida_kernwin.get_kernel_version().split(".")[:2]) >= (9, 2):   # Qt 6 since IDA 9.2
    from PySide6 import QtCore, QtGui, QtWidgets
else:
    from PyQt5 import QtCore, QtGui, QtWidgets

Qt = QtCore.Qt
TITLE = "CAMRA"
KIND, OLD, NEW, WHY = range(4)


def _label(small=False):
    label = QtWidgets.QLabel()
    label.setTextFormat(Qt.TextFormat.PlainText)   # names and strings of the binary are shown here: never as HTML
    label.setWordWrap(True)
    if small:
        font = QtGui.QFont(label.font())
        font.setPointSizeF(font.pointSizeF() * 0.9)
        label.setFont(font)
    return label


class _Form(ida_kernwin.PluginForm):
    def __init__(self, panel):
        ida_kernwin.PluginForm.__init__(self)
        self.panel = panel

    def OnCreate(self, form):
        self.panel.build(self.FormToPyQtWidget(form))

    def OnClose(self, form):
        self.panel.closed()


class Panel:
    def __init__(self, texts):
        self.t = texts
        self.store = core.Store()
        self.api = core.Api(self.store)
        self.form = None
        self.widget = None      # None while the window is closed
        self.function = None
        self.results = {}       # address -> [function, answer, applied, cost]: a call is never paid twice by mistake
        self.job = None         # threading.Event that stops the work in progress
        self.analysing = False  # that work is a call to the model

    # ------------------------------------------------------------ window

    def show(self, ea):
        function = database.read_function(ea) if self.job is None else None
        if function is None and self.job is None and self.widget is None:
            ida_kernwin.warning(self.t("nofunc"))
            return
        if self.widget is None:
            self.form = _Form(self)
            self.form.Show(TITLE, options=ida_kernwin.PluginForm.WOPN_PERSIST | ida_kernwin.PluginForm.WOPN_DP_RIGHT)
        else:
            ida_kernwin.activate_widget(ida_kernwin.find_widget(TITLE), True)
        if self.job is not None:   # one analysis at a time: the window comes to the front, nothing else
            if self.analysing:
                self.clock.start(1000)
                self.title.setText("%s  0x%X" % (self.function.name, self.function.address))
            return
        if function is None:
            self.say(self.t("nofunc"))
            return
        self.function = function
        self.display()

    def build(self, parent):
        t, W = self.t, QtWidgets
        self.widget = parent
        box = W.QVBoxLayout(parent)
        head = W.QHBoxLayout()
        self.title = _label()
        font = QtGui.QFont(self.title.font())
        font.setBold(True)
        self.title.setFont(font)
        self.model = W.QComboBox()
        self.model.addItems(core.MODELS)
        self.model.setCurrentText(self.store.get("model", core.MODELS[0]))
        self.model.setToolTip(t("model"))
        self.model.setAccessibleName(t("model"))
        head.addWidget(self.title, 1)
        head.addWidget(self.model)
        box.addLayout(head)
        self.question = W.QLineEdit()
        self.question.setPlaceholderText(t("question"))
        self.question.setAccessibleName(t("question"))
        self.question.setMaxLength(2000)
        box.addWidget(self.question)
        row = W.QHBoxLayout()
        self.go = W.QPushButton()
        self.go.clicked.connect(lambda *_: self.main_button())
        self.balance = _label(small=True)
        self.balance.setWordWrap(False)
        self.sign_out = W.QPushButton(t("signout"))
        self.sign_out.setFlat(True)
        self.sign_out.clicked.connect(lambda *_: self.leave())
        row.addWidget(self.go)
        row.addWidget(self.balance, 1)
        row.addWidget(self.sign_out)
        box.addLayout(row)
        self.note = _label(small=True)
        self.note.setText(t("note") + " " + t("legal"))
        box.addWidget(self.note)
        self.status = _label()
        box.addWidget(self.status)

        split = W.QSplitter(Qt.Orientation.Vertical)
        self.text = W.QPlainTextEdit()
        self.text.setReadOnly(True)
        split.addWidget(self.text)
        self.table = W.QTableWidget(0, 4)
        self.table.setHorizontalHeaderLabels([t("col.kind"), t("col.old"), t("col.new"), t("col.why")])
        self.table.verticalHeader().hide()
        self.table.setWordWrap(True)
        header = self.table.horizontalHeader()
        header.setSectionResizeMode(KIND, W.QHeaderView.ResizeMode.ResizeToContents)
        header.setSectionResizeMode(OLD, W.QHeaderView.ResizeMode.Stretch)
        header.setSectionResizeMode(NEW, W.QHeaderView.ResizeMode.Stretch)
        self.table.itemChanged.connect(lambda *_: self.buttons())
        split.addWidget(self.table)
        split.setStretchFactor(1, 2)
        box.addWidget(split, 1)
        foot = W.QHBoxLayout()
        self.apply_button, self.undo_button = W.QPushButton(t("apply")), W.QPushButton(t("undo"))
        self.apply_button.clicked.connect(lambda *_: self.apply())
        self.undo_button.clicked.connect(lambda *_: self.undo())
        foot.addWidget(self.apply_button)
        foot.addWidget(self.undo_button)
        foot.addStretch(1)
        box.addLayout(foot)
        self.clock = QtCore.QTimer(parent)
        self.clock.timeout.connect(self.tick)
        self.buttons()
        if self.api.key:
            self.read_balance()

    def closed(self):
        self.widget = None   # an analysis in progress goes on: it is paid, and shown when the window is opened again
        if not self.analysing:
            self.stop()

    def close(self):   # the database is being closed
        self.stop()
        if self.widget is not None and self.form is not None:
            self.form.Close(0)

    # ------------------------------------------------------------ display

    def say(self, text):
        if self.widget is not None:
            self.status.setText(text)

    def display(self):
        """The function under the cursor, with its analysis if it was already made since IDA started."""
        f = self.function
        self.title.setText("%s  0x%X" % (f.name, f.address))
        found = self.results.get(f.address)
        self.table.blockSignals(True)
        self.table.setRowCount(0)
        self.text.setPlainText("")
        messages = []
        if found:
            sent, answer, applied, cost = found
            self.text.setPlainText(answer.explanation)
            for change in answer.changes:
                self.add_row(change, applied)
            if not answer.readable:
                messages.append(self.t("unreadable"))
            elif not answer.changes:
                messages.append(self.t("none"))
            if cost:
                messages.append(self.t("cost", n=core.number(cost)))
            if applied:
                messages.append(self.t("applied", n=len(applied.done)))
                if applied.failed:
                    messages.append(self.t("failed", list=", ".join("%s (%s)" % (c.new[:40], self.t(why)) for c, why in applied.failed)))
            f = sent
        if not f.decompiled:
            messages.append(self.t("asm"))
        if f.sent < len(f.lines):
            messages.append(self.t("truncated", n=f.sent))
        self.table.resizeRowsToContents()
        self.table.blockSignals(False)
        self.say("\n".join(messages))
        self.buttons()

    def add_row(self, change, applied):
        row = self.table.rowCount()
        self.table.insertRow(row)
        where = self.t("line", n=change.line) if change.kind == "comment" else ""
        cells = [self.t("kind." + change.kind) + ("\n" + where if where else ""), change.old, change.new, change.why]
        for column, value in enumerate(cells):
            item = QtWidgets.QTableWidgetItem(value)
            flags = Qt.ItemFlag.ItemIsEnabled | Qt.ItemFlag.ItemIsSelectable
            if not applied:
                if column == KIND:
                    flags |= Qt.ItemFlag.ItemIsUserCheckable
                if column == NEW:
                    flags |= Qt.ItemFlag.ItemIsEditable   # a proposal can be corrected before it is applied
            item.setFlags(flags)
            if column == KIND:
                done = any(c is change for c, _ in applied.done) if applied else change.checked
                item.setCheckState(Qt.CheckState.Checked if done else Qt.CheckState.Unchecked)
            self.table.setItem(row, column, item)

    def chosen(self):
        """Proposals still checked, with the corrections of the user."""
        found = self.results.get(self.function.address) if self.function else None
        if not found or found[2]:
            return []
        changes = []
        for row, change in enumerate(found[1].changes[:self.table.rowCount()]):
            kind, new = self.table.item(row, KIND), self.table.item(row, NEW)
            if kind is None or new is None:
                continue
            change.checked, change.new = kind.checkState() == Qt.CheckState.Checked, new.text().strip()
            if change.checked:
                changes.append(change)
        return changes

    def buttons(self):
        if self.widget is None:
            return
        busy, key = self.job is not None, bool(self.api.key)
        found = self.results.get(self.function.address) if self.function else None
        self.go.setText(self.t("cancel" if busy else "signin" if not key else "again" if found else "analyze"))
        self.go.setEnabled(busy or not key or self.function is not None)
        self.sign_out.setVisible(key and not busy)
        self.balance.setVisible(key)
        for w in (self.model, self.question):
            w.setEnabled(not busy)
        self.apply_button.setEnabled(not busy and bool(self.chosen()))
        self.undo_button.setEnabled(not busy and bool(found and found[2] and found[2].done))

    # ------------------------------------------------------------ work outside the main thread

    def start(self, work, done):
        """work(stopped) in a thread, then done(result, error) in the main thread, unless it was stopped."""
        stop = self.job = threading.Event()
        self.since = time.monotonic()

        def finish(result, error):
            if self.job is stop:
                self.job, self.analysing = None, False
                if self.widget is not None:
                    self.clock.stop()
                done(result, error)
                self.buttons()
            return 1

        def run():
            result, error = None, None
            try:
                result = work(stop.is_set)
            except core.Stopped:
                return
            except Exception as e:   # shown to the user: a thread that dies in silence would leave the window waiting
                error = e
            if not stop.is_set():
                ida_kernwin.execute_sync(lambda: finish(result, error), ida_kernwin.MFF_FAST)

        threading.Thread(target=run, daemon=True).start()
        self.buttons()

    def stop(self):
        if self.job is not None:
            self.job.set()
            self.job, self.analysing = None, False
            if self.widget is not None:
                self.clock.stop()
                self.buttons()

    def tick(self):
        self.say(self.t("waiting", s=int(time.monotonic() - self.since)))

    def explain(self, error):
        if isinstance(error, core.ApiError):
            return self.t("err.key") if error.status == 401 else str(error)
        return self.t("err.network", error=error)

    # ------------------------------------------------------------ buttons

    def main_button(self):
        if self.job is not None:
            analysing = self.analysing
            self.stop()
            self.say(self.t("stopped") if analysing else "")
        elif not self.api.key:
            self.join()
        else:
            self.analyze()

    def join(self):
        def on_code(code, url):
            def show():
                if self.job is not None:
                    self.say(self.t("signin.wait", code=code))
                    if url.startswith("https://") or self.store.get("site"):
                        webbrowser.open(url)
                return 1
            ida_kernwin.execute_sync(show, ida_kernwin.MFF_FAST)

        def done(result, error):
            if error or result != "approved":
                self.say(self.explain(error) if error else self.t("signin.denied" if result == "denied" else "signin.expired"))
            else:
                self.say("")
                self.read_balance()

        self.start(lambda stopped: self.api.sign_in("IDA, " + platform.node(), on_code, stopped), done)

    def leave(self):
        self.store.set(key="")
        self.balance.setText("")
        self.buttons()

    def read_balance(self):
        def run():
            n = self.api.balance()

            def show():
                if self.widget is not None:
                    self.balance.setText(self.t("balance", n=core.number(n)) if n is not None else "")
                return 1
            ida_kernwin.execute_sync(show, ida_kernwin.MFF_FAST)
        threading.Thread(target=run, daemon=True).start()

    def analyze(self):
        self.say(self.t("reading"))
        function = database.read_function(self.function.address)   # the user may have changed it since the window was opened
        if function is None:
            self.say(self.t("nofunc"))
            return
        model, question = self.model.currentText(), self.question.text()
        self.store.set(model=model)

        def work(stopped):
            before = self.api.balance()
            text = self.api.chat(model, core.messages(function, question, self.t.language), stopped)
            after = self.api.balance()
            cost = before - after if before is not None and after is not None and before > after else 0
            return core.read_answer(text, function), cost, after

        def done(result, error):
            if error:
                self.say(self.explain(error))
                if isinstance(error, core.ApiError) and error.status == 401:
                    self.leave()
                return
            answer, cost, balance = result
            self.results[function.address] = [function, answer, None, cost]
            self.function = function
            if self.widget is not None:
                if balance is not None:
                    self.balance.setText(self.t("balance", n=core.number(balance)))
                self.display()

        self.start(work, done)
        self.analysing = True
        self.clock.start(1000)
        self.tick()

    def apply(self):
        changes = self.chosen()
        if not changes:
            return
        found = self.results[self.function.address]
        function = found[0]
        found[2] = applied = database.apply(function, changes)
        applied.project = None
        self.function = database.read_function(function.address) or function
        self.display()
        if applied.done:
            self.save_project(function, applied)

    def save_project(self, function, applied):
        """The names also go to the analysis project of the CAMRA app."""
        try:
            info = database.file_info()
            if info:
                rva = function.address - int(info["imageBase"], 16)
                summary = next((c.new for c, _ in applied.done if c.kind == "summary"), "")
                applied.project = (info, rva, core.save_function(info, rva, self.function.name, function.name, self.function.prototype, summary))
        except (OSError, ValueError, KeyError, TypeError, AttributeError) as e:
            self.say(self.status.text() + "\n" + self.t("err.project", error=e))

    def undo(self):
        found = self.results[self.function.address]
        applied = found[2]
        n = database.revert(applied)
        found[2] = None
        self.function = database.read_function(self.function.address) or self.function
        self.display()
        self.say(self.t("undone", n=n))
        if applied.project:
            try:
                core.restore_function(*applied.project)
            except (OSError, ValueError, KeyError, TypeError, AttributeError) as e:
                self.say(self.status.text() + "\n" + self.t("err.project", error=e))
