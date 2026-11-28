"""Virtualized multi-track timeline; edit intents are sent to the shared core."""
from PySide6.QtCore import QAbstractTableModel, QModelIndex, Qt, Signal
from PySide6.QtGui import QColor
from PySide6.QtWidgets import QAbstractItemView, QHeaderView, QTableView


class TrackModel(QAbstractTableModel):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.tracks = []
        self.frames = 0
        self.key_sets = []
        self.playhead = 0
        self.selected_keys = set()

    def replace(self, action):
        self.beginResetModel()
        self.selected_keys.clear()
        self.tracks = action["Layers"]
        self.frames = action["FrameCount"]
        self.key_sets = [{k["Frame"]: k for k in l["Keys"]} for l in self.tracks]
        self.endResetModel()

    def rowCount(self, parent=QModelIndex()):
        return 0 if parent.isValid() else len(self.tracks)

    def columnCount(self, parent=QModelIndex()):
        return 0 if parent.isValid() else self.frames

    def headerData(self, section, orientation, role=Qt.ItemDataRole.DisplayRole):
        if role == Qt.ItemDataRole.DisplayRole:
            return str(section) if orientation == Qt.Orientation.Horizontal else self.tracks[section]["Name"]
        return None

    def data(self, index, role=Qt.ItemDataRole.DisplayRole):
        if not index.isValid():
            return None
        key = self.key_sets[index.row()].get(index.column())
        if role == Qt.ItemDataRole.DisplayRole:
            return ("◆" if key.get("Interpolate") else "■") if key else ""
        if role == Qt.ItemDataRole.TextAlignmentRole:
            return int(Qt.AlignmentFlag.AlignCenter)
        if role == Qt.ItemDataRole.BackgroundRole:
            if (self.tracks[index.row()]["Id"], index.column()) in self.selected_keys:
                return QColor("#a55c15")
            if index.column() == self.playhead:
                return QColor("#354b68")
            if key:
                return QColor("#285c57")
        if role == Qt.ItemDataRole.ForegroundRole and (key or index.column() == self.playhead):
            return QColor("#f1f5f9")
        if role == Qt.ItemDataRole.ToolTipRole:
            return f"{self.tracks[index.row()]['Name']} · frame {index.column()}" + (" · key" if key else "")
        return None

    def set_playhead(self, frame):
        old, self.playhead = self.playhead, frame
        if not self.tracks:
            return
        for col in {old, frame}:
            if 0 <= col < self.frames:
                self.dataChanged.emit(self.index(0, col), self.index(len(self.tracks)-1, col),
                                      [Qt.ItemDataRole.BackgroundRole, Qt.ItemDataRole.ForegroundRole])


class CoreTrackTimeline(QTableView):
    navigate = Signal(str, int)
    move_key = Signal(str, int, int)
    shift_keys = Signal(object, int)
    selection_count = Signal(int)

    def __init__(self, parent=None):
        super().__init__(parent)
        self.tracks = TrackModel(self)
        self.setModel(self.tracks)
        self.setSelectionMode(QAbstractItemView.SelectionMode.SingleSelection)
        self.setEditTriggers(QAbstractItemView.EditTrigger.NoEditTriggers)
        self.horizontalHeader().setSectionResizeMode(QHeaderView.ResizeMode.Fixed)
        self.horizontalHeader().setDefaultSectionSize(30)
        self.verticalHeader().setDefaultSectionSize(24)
        self.setMinimumHeight(130)
        self._pressed = None
        self.batch_enabled = False

    def replace(self, action):
        self._pressed = None
        self.tracks.replace(action)
        self.selection_count.emit(0)

    def sync(self, ident, frame):
        self.tracks.set_playhead(frame)
        row = next((i for i, layer in enumerate(self.tracks.tracks) if layer["Id"] == ident), -1)
        if row >= 0 and 0 <= frame < self.tracks.frames:
            index = self.tracks.index(row, frame)
            self.setCurrentIndex(index)
            self.scrollTo(index, QAbstractItemView.ScrollHint.EnsureVisible)

    def selected_keys(self):
        return sorted(self.tracks.selected_keys)

    def clear_key_selection(self):
        self.tracks.selected_keys.clear()
        self.viewport().update()
        self.selection_count.emit(0)

    def toggle_key(self, ident, frame):
        if not self.batch_enabled:
            return
        selected = self.tracks.selected_keys
        row = next((i for i, t in enumerate(self.tracks.tracks) if t["Id"] == ident), -1)
        if row < 0 or frame not in self.tracks.key_sets[row]:
            return
        key = (ident, frame)
        if key in selected:
            selected.remove(key)
        elif len(selected) < 256:
            selected.add(key)
        self.viewport().update()
        self.selection_count.emit(len(selected))

    def mousePressEvent(self, event):
        index = self.indexAt(event.position().toPoint())
        if self.batch_enabled and index.isValid() and event.button() == Qt.MouseButton.LeftButton and event.modifiers() & Qt.KeyboardModifier.ControlModifier:
            self._pressed = None
            self.toggle_key(self.tracks.tracks[index.row()]["Id"], index.column())
            event.accept()
            return
        self._pressed = (index.row(), index.column()) if index.isValid() and event.button() == Qt.MouseButton.LeftButton else None
        super().mousePressEvent(event)

    def mouseReleaseEvent(self, event):
        start, self._pressed = self._pressed, None
        index = self.indexAt(event.position().toPoint())
        super().mouseReleaseEvent(event)
        if start is None or not index.isValid() or event.button() != Qt.MouseButton.LeftButton:
            return
        row, col = start
        if row >= len(self.tracks.tracks):
            return
        ident = self.tracks.tracks[row]["Id"]
        if row == index.row() and col != index.column() and col in self.tracks.key_sets[row]:
            if self.batch_enabled and (ident, col) in self.tracks.selected_keys:
                self.shift_keys.emit(self.selected_keys(), index.column() - col)
            else:
                self.move_key.emit(ident, col, index.column())
        else:
            self.navigate.emit(self.tracks.tracks[index.row()]["Id"], index.column())
