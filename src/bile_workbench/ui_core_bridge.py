"""Optional core dialog; existing Workbench editors remain independent."""
from pathlib import Path
from PySide6.QtCore import QThread, Signal
from PySide6.QtWidgets import (QComboBox, QDialog, QFileDialog, QFormLayout, QHBoxLayout,
                               QLabel, QLineEdit, QMessageBox, QPushButton, QTextEdit, QVBoxLayout)
from .core_bridge import AnimationCoreClient, configured_core_executable


class CoreJob(QThread):
    succeeded = Signal(str)
    failed = Signal(str)

    def __init__(self, executable, command, project, output, donor, atlas_xml, atlas_png, batch, parent):
        super().__init__(parent)
        self.args = executable, command, project, output, donor, atlas_xml, atlas_png, batch

    def run(self):
        try:
            executable, command, project, output, donor, atlas_xml, atlas_png, batch = self.args
            client = AnimationCoreClient(executable)
            if command == "sprite-pack-project":
                result = client.pack_project(project, output)
            elif command == "sprite-unpack-project":
                result = str(client.unpack_project(project, output))
            elif command == "sprite-profile":
                result = client.extract_profile(donor, output)
            elif command == "sprite-new":
                result = client.create(atlas_xml, atlas_png, output)
            elif command == "sprite-edit":
                result = client.edit(project, batch, output)
            else:
                result = client.execute(command, project, output, donor)
            self.succeeded.emit(result)
        except Exception as exc:
            self.failed.emit(str(exc))


class AnimationCoreDialog(QDialog):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.setWindowTitle("BILE Studio Core · experimental")
        self.resize(760, 550)
        self.job = None
        layout = QVBoxLayout(self)
        layout.addWidget(QLabel("Choose a trusted BILE Studio CLI. Native game compatibility is Unknown."))
        form = QFormLayout()
        layout.addLayout(form)
        self.exe = self._path(form, "Core executable", "BILE Studio CLI (WC4.AnimationStudio.Cli.exe WC4.AnimationStudio.Cli WC4.AnimationStudio.Cli.dll)", False)
        self.exe.setText(configured_core_executable())
        self.project = self._path(form, "Authoring project", "Authoring project (*.wc4anim.json)", False)
        self.mode = QComboBox()
        self.mode.addItems(["sprite-new", "sprite-edit", "sprite-validate", "sprite-plan", "sprite-bin", "sprite-zip", "sprite-profile", "sprite-pack-project", "sprite-unpack-project"])
        form.addRow("Command", self.mode)
        self.atlas_xml = self._path(form, "Atlas XML", "XML (*.xml)", False)
        self.atlas_png = self._path(form, "Atlas PNG", "PNG (*.png)", False)
        self.batch = self._path(form, "Edit batch", "JSON (*.json)", False)
        self.donor = self._path(form, "Exact donor or profile", "BILE or profile (*.bin *.json)", False)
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
                if self.mode.currentText() == "sprite-unpack-project":
                    parent = QFileDialog.getExistingDirectory(self, "Choose parent for a new project directory")
                    if parent:
                        field.setText(str(Path(parent) / "extracted-project"))
                    return
                suffix = {"sprite-pack-project": "Portable project (*.wc4anim.zip)", "sprite-profile": "Profile (*.json)", "sprite-new": "Project (*.wc4anim.json)", "sprite-edit": "Project (*.wc4anim.json)", "sprite-plan": "JSON (*.json)", "sprite-bin": "BILE (*.bin)", "sprite-zip": "ZIP (*.zip)"}.get(self.mode.currentText(), pattern)
                value, _ = QFileDialog.getSaveFileName(self, label, "", suffix)
            else:
                selected_pattern = "Portable project (*.wc4anim.zip)" if field is self.project and self.mode.currentText() == "sprite-unpack-project" else pattern
                value, _ = QFileDialog.getOpenFileName(self, label, "", selected_pattern)
            if value:
                field.setText(value)
        button.clicked.connect(select)
        form.addRow(label, row)
        return field

    def _mode_changed(self):
        command = self.mode.currentText()
        self.project.setEnabled(command not in ("sprite-new", "sprite-profile"))
        self.atlas_xml.setEnabled(command == "sprite-new")
        self.atlas_png.setEnabled(command == "sprite-new")
        self.batch.setEnabled(command == "sprite-edit")
        self.donor.setEnabled(command in ("sprite-bin", "sprite-zip", "sprite-profile"))
        self.output.setEnabled(command != "sprite-validate")

    def _run(self):
        if self.job is not None and self.job.isRunning():
            return
        command = self.mode.currentText()
        required = [self.exe]
        if command != "sprite-profile":
            required += [self.atlas_xml, self.atlas_png] if command == "sprite-new" else [self.project]
        if command == "sprite-edit":
            required.append(self.batch)
        if command != "sprite-validate":
            required.append(self.output)
        if command in ("sprite-bin", "sprite-zip", "sprite-profile"):
            required.append(self.donor)
        if any(not field.text().strip() for field in required):
            self.result.setPlainText("Select all required input and new output paths.")
            return
        if command in ("sprite-bin", "sprite-zip") and QMessageBox.question(
            self, "Experimental", "Create an isolated research candidate? Native game compatibility is Unknown."
        ) != QMessageBox.StandardButton.Yes:
            return
        self.job = CoreJob(Path(self.exe.text()), command, Path(self.project.text()),
                           Path(self.output.text()) if self.output.text() else None,
                           Path(self.donor.text()) if self.donor.text() else None,
                           Path(self.atlas_xml.text()), Path(self.atlas_png.text()), Path(self.batch.text()), self)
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
