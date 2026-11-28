"""Optional core dialog; existing Workbench editors remain independent."""
from pathlib import Path
from PySide6.QtCore import QThread, Signal
from PySide6.QtWidgets import (QComboBox, QDialog, QFileDialog, QFormLayout, QHBoxLayout,
                               QLabel, QLineEdit, QMessageBox, QPushButton, QTextEdit, QVBoxLayout)
from .core_bridge import AnimationCoreClient


class CoreJob(QThread):
    succeeded = Signal(str)
    failed = Signal(str)

    def __init__(self, executable, command, project, output, donor, parent):
        super().__init__(parent)
        self.args = executable, command, project, output, donor

    def run(self):
        try:
            executable, command, project, output, donor = self.args
            self.succeeded.emit(AnimationCoreClient(executable).execute(command, project, output, donor))
        except Exception as exc:
            self.failed.emit(str(exc))


class AnimationCoreDialog(QDialog):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.setWindowTitle("Animation Studio Core · experimental")
        self.resize(700, 420)
        self.job = None
        layout = QVBoxLayout(self)
        layout.addWidget(QLabel("Use a locally installed, trusted Animation Studio CLI. Native game compatibility is Unknown."))
        form = QFormLayout()
        layout.addLayout(form)
        self.exe = self._path(form, "Core executable", "Animation Studio CLI (WC4.AnimationStudio.Cli.exe)", False)
        self.project = self._path(form, "Authoring project", "Authoring project (*.wc4anim.json)", False)
        self.mode = QComboBox()
        self.mode.addItems(["sprite-validate", "sprite-plan", "sprite-bin", "sprite-zip"])
        form.addRow("Command", self.mode)
        self.donor = self._path(form, "Exact donor", "BILE (*.bin)", False)
        self.output = self._path(form, "New output", "All files (*)", True)
        self.result = QTextEdit()
        self.result.setReadOnly(True)
        layout.addWidget(self.result)
        self.run_button = QPushButton("Run core")
        self.run_button.clicked.connect(self._run)
        layout.addWidget(self.run_button)
        self.mode.currentTextChanged.connect(self._mode_changed)
        self._mode_changed()

    def _path(self, form, label, pattern, save):
        field = QLineEdit()
        button = QPushButton("Browse")
        row = QHBoxLayout()
        row.addWidget(field)
        row.addWidget(button)
        def select():
            if save:
                suffix = {"sprite-plan": "JSON (*.json)", "sprite-bin": "BILE (*.bin)", "sprite-zip": "ZIP (*.zip)"}.get(self.mode.currentText(), pattern)
                value, _ = QFileDialog.getSaveFileName(self, label, "", suffix)
            else:
                value, _ = QFileDialog.getOpenFileName(self, label, "", pattern)
            if value:
                field.setText(value)
        button.clicked.connect(select)
        form.addRow(label, row)
        return field

    def _mode_changed(self):
        command = self.mode.currentText()
        self.donor.setEnabled(command in ("sprite-bin", "sprite-zip"))
        self.output.setEnabled(command != "sprite-validate")

    def _run(self):
        if self.job is not None and self.job.isRunning():
            return
        command = self.mode.currentText()
        if not self.exe.text() or not self.project.text():
            self.result.setPlainText("Select a trusted CLI executable and project.")
            return
        if command in ("sprite-bin", "sprite-zip") and QMessageBox.question(
            self, "Experimental", "Create an isolated research candidate? Native game compatibility is Unknown."
        ) != QMessageBox.StandardButton.Yes:
            return
        self.job = CoreJob(Path(self.exe.text()), command, Path(self.project.text()),
                           Path(self.output.text()) if self.output.text() else None,
                           Path(self.donor.text()) if self.donor.text() else None, self)
        self.run_button.setEnabled(False)
        self.result.setPlainText("Running core...")
        self.job.succeeded.connect(self.result.setPlainText)
        self.job.failed.connect(lambda reason: self.result.setPlainText("Rejected: " + reason))
        self.job.finished.connect(lambda: self.run_button.setEnabled(True))
        self.job.start()

    def reject(self):
        if self.job is None or not self.job.isRunning():
            super().reject()

    def closeEvent(self, event):
        if self.job is not None and self.job.isRunning():
            event.ignore()
        else:
            super().closeEvent(event)
