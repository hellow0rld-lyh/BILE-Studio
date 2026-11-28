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

    def replace(self, action):
        self.beginResetModel()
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

    def replace(self, action):
        self._pressed = None
        self.tracks.replace(action)

    def sync(self, ident, frame):
        self.tracks.set_playhead(frame)
        row = next((i for i, layer in enumerate(self.tracks.tracks) if layer["Id"] == ident), -1)
        if row >= 0 and 0 <= frame < self.tracks.frames:
            index = self.tracks.index(row, frame)
            self.setCurrentIndex(index)
            self.scrollTo(index, QAbstractItemView.ScrollHint.EnsureVisible)

    def mousePressEvent(self, event):
        index = self.indexAt(event.position().toPoint())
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
            self.move_key.emit(ident, col, index.column())
        else:
            self.navigate.emit(self.tracks.tracks[index.row()]["Id"], index.column())
