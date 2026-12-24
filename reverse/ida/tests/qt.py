import os

if os.environ.get("CAMRA_TEST_IDA", "9.5") >= "9.2":
    from PySide6 import QtCore, QtWidgets  # noqa: F401
else:
    from PyQt5 import QtCore, QtWidgets  # noqa: F401
