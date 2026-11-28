"""Read-only visual atlas selector using a core-verified sample."""
import io
from PIL import Image
from PySide6.QtCore import Qt
from PySide6.QtGui import QImage, QPixmap
from PySide6.QtWidgets import (QDialog, QDialogButtonBox, QHBoxLayout, QLabel, QLineEdit,
                               QListWidget, QListWidgetItem, QVBoxLayout, QWidget)
from .core_authoring_session import verified_atlas_bytes


class AtlasPicker(QDialog):
    def __init__(self, sample, current="", parent=None):
        super().__init__(parent)
        self.setWindowTitle("Select atlas sprite")
        self.resize(640, 460)
        self.chosen = None
        self.atlas = Image.open(io.BytesIO(verified_atlas_bytes(sample))).convert("RGBA")
        if self.atlas.size != (sample["atlasWidth"], sample["atlasHeight"]):
            raise ValueError("Atlas dimensions disagree with core.")
        self.rects = {s["name"]: s for s in sample["sprites"]}
        root = QVBoxLayout(self)
        root.addWidget(QLabel(f"Atlas {self.atlas.width} × {self.atlas.height} · {len(self.rects)} sprites"))
        self.search = QLineEdit()
        self.search.setPlaceholderText("Filter sprite names…")
        root.addWidget(self.search)
        row = QHBoxLayout()
        root.addLayout(row, 1)
        self.entries = QListWidget()
        row.addWidget(self.entries, 1)
        panel = QWidget()
        preview = QVBoxLayout(panel)
        self.image = QLabel()
        self.image.setMinimumSize(200, 200)
        self.image.setAlignment(Qt.AlignmentFlag.AlignCenter)
        self.image.setStyleSheet("background: #34383e; border: 1px solid #666;")
        self.details = QLabel()
        self.details.setWordWrap(True)
        preview.addWidget(self.image, 1)
        preview.addWidget(self.details)
        row.addWidget(panel, 1)
        self.buttons = QDialogButtonBox(QDialogButtonBox.StandardButton.Ok | QDialogButtonBox.StandardButton.Cancel)
        root.addWidget(self.buttons)
        self.buttons.accepted.connect(self._choose)
        self.buttons.rejected.connect(self.reject)
        self.entries.currentItemChanged.connect(self._preview)
        self.entries.itemDoubleClicked.connect(lambda _: self._choose())
        self.search.textChanged.connect(self._filter)
        self._filter("")
        matches = self.entries.findItems(current, Qt.MatchFlag.MatchExactly)
        if matches:
            self.entries.setCurrentItem(matches[0])

    def _filter(self, text):
        old = self.entries.currentItem()
        previous = old.text() if old else None
        self.entries.clear()
        for name in self.rects:
            if text.casefold() in name.casefold():
                self.entries.addItem(QListWidgetItem(name))
        matches = self.entries.findItems(previous or "", Qt.MatchFlag.MatchExactly)
        if matches:
            self.entries.setCurrentItem(matches[0])
        elif self.entries.count():
            self.entries.setCurrentRow(0)
        else:
            self._preview(None, None)

    def _preview(self, item, _previous):
        self.buttons.button(QDialogButtonBox.StandardButton.Ok).setEnabled(item is not None)
        if item is None:
            self.image.clear()
            self.details.clear()
            return
        r = self.rects[item.text()]
        x, y, w, h = (r[k] for k in ("x", "y", "width", "height"))
        crop = self.atlas.crop((x, y, x+w, y+h))
        crop.thumbnail((250, 250), Image.Resampling.NEAREST)
        q = QImage(crop.tobytes(), crop.width, crop.height, crop.width*4, QImage.Format.Format_RGBA8888).copy()
        self.image.setPixmap(QPixmap.fromImage(q))
        self.details.setText(f"{item.text()} · {w} × {h} px · atlas ({x}, {y})")

    def _choose(self):
        item = self.entries.currentItem()
        if item:
            self.chosen = item.text()
            self.accept()
