"""Visual consumer of the versioned core: no local timeline evaluation or BILE writing."""
from __future__ import annotations

import io
import math
import uuid
from pathlib import Path
from functools import partial

from PIL import Image
import numpy as np
from PySide6.QtCore import QThread, Signal, Qt, QTimer, QPointF, QRectF
from PySide6.QtGui import QImage, QPixmap, QTransform, QColor, QPen, QShortcut, QKeySequence
from PySide6.QtWidgets import (QCheckBox, QComboBox, QDialog, QFileDialog, QFormLayout, QGraphicsScene,
                               QGraphicsView, QHBoxLayout, QInputDialog, QLabel, QLineEdit,
                               QMessageBox, QPushButton, QSpinBox, QSlider, QSplitter, QTextEdit, QVBoxLayout, QWidget)
from .core_bridge import AnimationCoreClient, CoreBridgeError, configured_core_executable
from .ui_core_timeline import CoreTrackTimeline
from .ui_core_atlas import AtlasPicker
from .core_authoring_session import CoreAuthoringSession, verified_atlas_bytes


def render_sample(scene: QGraphicsScene, sample: dict, atlas=None, cache=None, ghosts=()):
    """Render only core-resolved draw instructions; RGBA colour is packed little-endian."""
    if atlas is None:
        atlas = Image.open(io.BytesIO(verified_atlas_bytes(sample))).convert("RGBA")
    if atlas.size != (sample["atlasWidth"], sample["atlasHeight"]):
        raise ValueError("Atlas dimensions disagree with core.")
    rects = {s["name"]: s for s in sample["sprites"]}
    scene.clear()
    if cache is None:
        cache = {}
    poses = {p["id"]: p["pose"] for p in sample.get("poses", [])}
    draws = [(d, opacity, True) for frame, opacity in ghosts for d in frame]
    draws += [(d, 1.0, False) for d in sample["draws"]]
    for order, (draw, opacity, ghost) in enumerate(draws):
        name, colour = draw["sprite"], draw["colour"]
        rect = rects[name]
        w, h = rect["width"], rect["height"]
        key = (name, colour)
        if key not in cache:
            x, y = rect["x"], rect["y"]
            rgba = np.asarray(atlas.crop((x, y, x+w, y+h)), dtype=np.uint16)
            factor = np.array([(colour >> (8*i)) & 255 for i in range(4)], dtype=np.uint16)
            data = ((rgba * factor + 127) // 255).astype(np.uint8).tobytes()
            image = QImage(data, w, h, w*4, QImage.Format.Format_RGBA8888).copy()
            if len(cache) >= 128:
                cache.clear()
            cache[key] = QPixmap.fromImage(image)
        a, b, c, d, tx, ty = draw["affine"]
        item = scene.addPixmap(cache[key])
        item.setTransform(QTransform(a, b, c, d, tx-a*w/2-c*h/2, ty-b*w/2-d*h/2))
        item.setZValue(order)
        item.setOpacity(opacity)
        item.setData(0, None if ghost else draw.get("id"))
        if ghost:
            item.setAcceptedMouseButtons(Qt.MouseButton.NoButton)
            continue
        pose = poses.get(draw.get("id")) or {}
        px, py = pose.get("PivotX", 0), pose.get("PivotY", 0)
        item.setData(1, QPointF(tx+a*px+c*py, ty+b*px+d*py))
        if draw.get("id") is not None:
            from PySide6.QtWidgets import QGraphicsItem
            item.setFlag(QGraphicsItem.GraphicsItemFlag.ItemIsSelectable, True)
    scene.setSceneRect(scene.itemsBoundingRect().adjusted(-20, -20, 20, 20))


class CoreCanvas(QGraphicsView):
    """Keep a stable camera while scrubbing; emit core translation intents."""
    translate = Signal(str, float, float)
    transform_world = Signal(str, float, float)
    def __init__(self, scene):
        super().__init__(scene)
        self.setTransformationAnchor(QGraphicsView.ViewportAnchor.AnchorUnderMouse)
        self.setResizeAnchor(QGraphicsView.ViewportAnchor.AnchorViewCenter)
        self.translation_enabled = False
        self.transform_enabled = False
        self.mode = "move"
        self.active_id = None
        self._drag = None

    def _active_item(self):
        return next((i for i in self.scene().items() if i.data(0) == self.active_id), None) if self.active_id else None

    def _anchor(self, item):
        anchor = item.data(1)
        return anchor if anchor is not None else item.mapToScene(item.boundingRect().center())

    def _handles(self, item):
        anchor = self._anchor(item)
        scale = max(abs(self.transform().m11()), .001)
        radius = max(32 / scale, max(item.sceneBoundingRect().width(), item.sceneBoundingRect().height()) / 2 + 18 / scale)
        return anchor, anchor + QPointF(radius, 0), anchor + QPointF(0, -radius)

    def drawForeground(self, painter, rect):
        super().drawForeground(painter, rect)
        item = self._active_item()
        if item is None or not self.transform_enabled:
            return
        anchor, scale, rotate = self._handles(item)
        unit = 1 / max(abs(self.transform().m11()), .001)
        pen = QPen(QColor("#ffca59"))
        pen.setCosmetic(True)
        pen.setWidth(2)
        painter.setPen(pen)
        painter.drawLine(anchor + QPointF(-6*unit, 0), anchor + QPointF(6*unit, 0))
        painter.drawLine(anchor + QPointF(0, -6*unit), anchor + QPointF(0, 6*unit))
        painter.drawLine(anchor, scale)
        painter.drawLine(anchor, rotate)
        painter.setBrush(QColor("#f5a623"))
        painter.drawRect(QRectF(scale.x()-5*unit, scale.y()-5*unit, 10*unit, 10*unit))
        painter.drawEllipse(rotate, 5*unit, 5*unit)

    def mousePressEvent(self, event):
        self._drag = None
        if event.button() == Qt.MouseButton.LeftButton:
            point = event.position().toPoint()
            world = self.mapToScene(point)
            item = next((i for i in self.items(point) if i.data(0) is not None), None)
            mode = self.mode
            active = self._active_item()
            if self.transform_enabled and active is not None:
                anchor, scale, rotate = self._handles(active)
                for handle, kind in ((scale, "scale"), (rotate, "rotate")):
                    if (self.mapFromScene(handle)-point).manhattanLength() <= 12:
                        self._drag = (active.data(0), point, world, anchor, kind)
                        event.accept()
                        return
            if item is not None and item.data(0) is not None:
                if self.transform_enabled and event.modifiers() & Qt.KeyboardModifier.ControlModifier:
                    mode = "rotate"
                elif self.transform_enabled and event.modifiers() & Qt.KeyboardModifier.ShiftModifier:
                    mode = "scale"
                if (mode == "move" and self.translation_enabled) or (mode != "move" and self.transform_enabled):
                    self._drag = (item.data(0), point, world, self._anchor(item), mode)
        super().mousePressEvent(event)

    def mouseReleaseEvent(self, event):
        drag, self._drag = self._drag, None
        super().mouseReleaseEvent(event)
        if drag is None or event.button() != Qt.MouseButton.LeftButton:
            return
        ident, start, scene_start, anchor, mode = drag
        end = event.position().toPoint()
        if (end - start).manhattanLength() < 3:
            return
        world = self.mapToScene(end)
        delta = world - scene_start
        if mode == "move":
            self.translate.emit(ident, delta.x(), delta.y())
            return
        a, b = scene_start - anchor, world - anchor
        length = math.hypot(a.x(), a.y())
        if length < .01:
            return
        degrees = math.degrees(math.atan2(b.y(), b.x())-math.atan2(a.y(), a.x())) if mode == "rotate" else 0.0
        factor = max(.001, min(1000, math.hypot(b.x(), b.y()) / length)) if mode == "scale" else 1.0
        self.transform_world.emit(ident, degrees, factor)

    def wheelEvent(self, event):
        current = self.transform().m11()
        factor = 1.15 if event.angleDelta().y() > 0 else 1 / 1.15
        if event.angleDelta().y() and 0.02 <= current * factor <= 100:
            self.scale(factor, factor)
        event.accept()

    def fit_content(self):
        self.fitInView(self.scene().sceneRect(), Qt.AspectRatioMode.KeepAspectRatio)


class _Job(QThread):
    value = Signal(object)
    error = Signal(str)

    def __init__(self, operation, parent):
        super().__init__(parent)
        self.operation = operation

    def run(self):
        try:
            self.value.emit(self.operation())
        except Exception as exc:
            self.error.emit(str(exc))


class CoreVisualDialog(QDialog):
    """A bounded authoring UI with real rendering and shared edit commands."""
    def __init__(self, client: AnimationCoreClient, project: Path | None, parent=None, new_inputs=None):
        super().__init__(parent)
        self.setWindowTitle("BILE Studio Core · sprite authoring")
        self.resize(1080, 760)
        self.setMinimumSize(740, 580)
        self.session = None
        self.job = None
        self.sample_data = None
        self._callback = None
        self._refreshing = False
        self.play_frames = None
        self._preview_action = None
        self._range_action = None
        self.play_atlas = None
        self.play_cache = {}
        self.timer = QTimer(self)
        self.timer.setInterval(42)
        self.timer.timeout.connect(self._tick)
        root = QVBoxLayout(self)
        self.status = QLabel("Opening core project…")
        root.addWidget(self.status)
        self.recovery_status = QLabel("Recovery off")
        self.recovery_status.setWordWrap(True)
        root.addWidget(self.recovery_status)
        self.panel = QWidget()
        root.addWidget(self.panel, 1)
        layout = QVBoxLayout(self.panel)
        controls = QHBoxLayout()
        layout.addLayout(controls)
        self.actions = QComboBox()
        self.layers = QComboBox()
        self.frame = QSpinBox()
        self.frame.setRange(0, 0)
        for text, control in [("Action", self.actions), ("Layer", self.layers), ("Frame", self.frame)]:
            controls.addWidget(QLabel(text))
            controls.addWidget(control, 1)
        self.slider = QSlider(Qt.Orientation.Horizontal)
        self.slider.setRange(0, 0)
        self.slider.valueChanged.connect(self.frame.setValue)
        self.frame.valueChanged.connect(self.slider.setValue)
        playback = QHBoxLayout()
        playback.addWidget(self.slider, 1)
        self.keys = QComboBox()
        self.keys.addItem("Jump to key", None)
        self.keys.activated.connect(lambda _: self.frame.setValue(self.keys.currentData()) if self.keys.currentData() is not None else None)
        playback.addWidget(self.keys)
        self.play = QPushButton("Play")
        self.play.clicked.connect(lambda: self._safe(self._toggle_play))
        layout.addLayout(playback)
        playback.addWidget(self.play)
        fit_button = QPushButton("Fit canvas")
        fit_button.clicked.connect(lambda: self.view.fit_content())
        playback.addWidget(fit_button)
        options = QHBoxLayout()
        layout.addLayout(options)
        self.onion = QCheckBox("Onion skin")
        self.onion.toggled.connect(self._preview_options_changed)
        options.addWidget(self.onion)
        self.ghost_count = QSpinBox()
        self.ghost_count.setRange(1,3)
        self.ghost_count.setValue(1)
        self.ghost_count.valueChanged.connect(self._preview_options_changed)
        options.addWidget(QLabel("Adjacent frames"))
        options.addWidget(self.ghost_count)
        self.range_start = QSpinBox()
        self.range_end = QSpinBox()
        for label, widget in [("In", self.range_start), ("Out", self.range_end)]:
            options.addWidget(QLabel(label))
            options.addWidget(widget)
        self.range_start.valueChanged.connect(self._range_changed)
        self.range_end.valueChanged.connect(self._range_changed)
        self.loop = QCheckBox("Loop")
        self.loop.setChecked(True)
        options.addWidget(self.loop)
        self.speed = QComboBox()
        for name, fps in [("0.5×",12),("1×",24),("2×",48)]:
            self.speed.addItem(name,fps)
        self.speed.setCurrentIndex(1)
        self.speed.currentIndexChanged.connect(lambda _: self.timer.setInterval(round(1000/self.speed.currentData())))
        options.addWidget(self.speed)
        options.addStretch(1)
        self.scene = QGraphicsScene(self)
        self.view = CoreCanvas(self.scene)
        self._camera_action = None
        self._camera_has_draws = False
        self.view.setBackgroundBrush(Qt.GlobalColor.darkGray)
        self.scene.selectionChanged.connect(self._select_draw)
        self.view.translate.connect(self._translate_world)
        self.view.transform_world.connect(self._transform_world)
        self.canvas_mode = QComboBox()
        for name, mode in [("Move", "move"), ("Rotate", "rotate"), ("Scale", "scale")]:
            self.canvas_mode.addItem(name, mode)
        self.canvas_mode.currentIndexChanged.connect(lambda _: setattr(self.view, "mode", self.canvas_mode.currentData()))
        self.canvas_mode.setEnabled(False)
        playback.addWidget(self.canvas_mode)
        self.canvas_mode.setToolTip("Drag sprite or anchor handles; Ctrl rotates, Shift scales.")
        self.preview_splitter = QSplitter(Qt.Orientation.Vertical)
        self.preview_splitter.setChildrenCollapsible(False)
        self.preview_splitter.addWidget(self.view)
        self.timeline = CoreTrackTimeline(self)
        self.preview_splitter.addWidget(self.timeline)
        self.preview_splitter.setStretchFactor(0, 3)
        self.preview_splitter.setStretchFactor(1, 1)
        self.preview_splitter.setSizes([270, 160])
        layout.addWidget(self.preview_splitter, 1)
        self.timeline.navigate.connect(self._track_navigate)
        self.timeline.move_key.connect(self._track_move)
        self.timeline.shift_keys.connect(self._shift_keys)
        group = QHBoxLayout()
        self.group_status = QLabel("Ctrl-click keys to select a group")
        layout.addWidget(self.group_status)
        self._key_clipboard = None
        self.copy_keys_button = QPushButton("Copy keys")
        self.paste_keys_button = QPushButton("Paste here")
        self.delete_keys_button = QPushButton("Delete keys")
        for button, callback in [(self.copy_keys_button, self._copy_keys),
                                 (self.paste_keys_button, self._paste_keys),
                                 (self.delete_keys_button, self._delete_selected_keys)]:
            button.setEnabled(False)
            button.clicked.connect(lambda checked=False, cb=callback: self._safe(cb))
            group.addWidget(button)
        self.shift_button = QPushButton("Shift keys")
        self.shift_button.setEnabled(False)
        self.shift_button.clicked.connect(lambda: self._safe(self._shift_prompt))
        group.addWidget(self.shift_button)
        self.clear_selection_button = QPushButton("Clear selection")
        self.clear_selection_button.clicked.connect(self.timeline.clear_key_selection)
        group.addWidget(self.clear_selection_button)
        layout.addLayout(group)
        self.timeline.selection_count.connect(self._key_selection_changed)
        self.shortcuts = []
        for widget in (self.view, self.timeline):
            for key, callback in [("Space", self._toggle_play), ("Left", lambda: self._step(-1)),
                                  ("Right", lambda: self._step(1)), ("Home", lambda: self._seek(self.range_start.value())),
                                  ("End", lambda: self._seek(self.range_end.value())),
                                  ("PgUp", lambda: self._jump_key(-1)), ("PgDown", lambda: self._jump_key(1)),
                                  ("Ctrl+Z", self.undo), ("Ctrl+Y", self.redo),
                                  ("Ctrl+C", self._copy_keys), ("Ctrl+V", self._paste_keys),
                                  ("Delete", self._delete_selected_keys)]:
                shortcut = QShortcut(QKeySequence(key), widget)
                shortcut.setContext(Qt.ShortcutContext.WidgetWithChildrenShortcut)
                shortcut.activated.connect(lambda cb=callback: self._safe(cb))
                self.shortcuts.append(shortcut)

        self.track_zoom = QSlider(Qt.Orientation.Horizontal)
        self.track_zoom.setRange(18, 64)
        self.track_zoom.setValue(30)
        self.track_zoom.valueChanged.connect(self.timeline.horizontalHeader().setDefaultSectionSize)
        playback.addWidget(QLabel("Track zoom"))
        playback.addWidget(self.track_zoom)
        form = QFormLayout()
        layout.addLayout(form)
        self.sprite = QComboBox()
        self.parent_layer = QComboBox()
        self.values = {}
        sprite_row = QHBoxLayout()
        sprite_row.addWidget(self.sprite, 1)
        atlas_button = QPushButton("Browse atlas")
        atlas_button.clicked.connect(lambda: self._safe(self._browse_atlas))
        sprite_row.addWidget(atlas_button)
        self.atlas_edit_button = QPushButton("Add / replace PNGs")
        self.atlas_edit_button.clicked.connect(lambda: self._safe(self._edit_atlas_prompt))
        self.atlas_edit_button.setEnabled(False)
        sprite_row.addWidget(self.atlas_edit_button)
        form.addRow("Sprite", sprite_row)
        form.addRow("Parent", self.parent_layer)
        for field, default in [("X", "0"), ("Y", "0"), ("Rotation", "0"), ("ScaleX", "1"), ("ScaleY", "1"),
                               ("Shear", "0"), ("PivotX", "0"), ("PivotY", "0"), ("Colour", "4294967295")]:
            entry = QLineEdit(default)
            self.values[field] = entry
        for label, fields in [("Position", ("X","Y")), ("Rotation / scale", ("Rotation","ScaleX","ScaleY")),
                              ("Shear / pivot", ("Shear","PivotX","PivotY")), ("Packed RGBA", ("Colour",))]:
            row = QHBoxLayout()
            for field in fields:
                row.addWidget(QLabel(field))
                row.addWidget(self.values[field])
            form.addRow(label, row)
        self.visible = QComboBox()
        self.visible.addItems(["Visible", "Hidden"])
        self.draw = QComboBox()
        self.draw.addItems(["Draw sprite", "Anchor only"])
        self.interpolation = QComboBox()
        self.interpolation.addItems(["Hold", "Linear"])
        row = QHBoxLayout()
        for widget in (self.visible, self.draw, self.interpolation):
            row.addWidget(widget)
        form.addRow("Key flags", row)
        for specs in [
            [("Add action", self.add_action), ("Clone action", self.clone_action), ("Delete action", self.delete_action),
             ("Rename / resize", self.update_action), ("Undo", self.undo), ("Redo", self.redo)],
            [("Add layer", self.add_layer), ("Clone layer", self.clone_layer),
             ("Delete layer", self.delete_layer), ("Layer up", partial(self.move_layer, -1)), ("Layer down", partial(self.move_layer, 1)),
             ("Name / parent", self.update_layer)],
            [("Set key", self.set_key), ("Delete key", self.delete_key),
             ("Move key", self.move_key), ("Insert frame", partial(self.frame_edit, True)), ("Delete frame", partial(self.frame_edit, False)),
             ("Save as", self.save_as), ("Save portable", self.save_portable)],
            [("Enable recovery", self.enable_recovery), ("Disable recovery", self.disable_recovery)],
        ]:
            row = QHBoxLayout()
            layout.addLayout(row)
            for text, method in specs:
                button = QPushButton(text)
                button.clicked.connect(lambda checked=False, method=method: self._safe(method))
                row.addWidget(button)
        export_row = QHBoxLayout()
        layout.addLayout(export_row)
        self.preflight_button = QPushButton("Check project")
        self.export_button = QPushButton("Export current snapshot…")
        self.verify_bundle_button = QPushButton("Verify resource ZIP")
        for button, callback in [(self.preflight_button, self._preflight), (self.export_button, self._export_prompt), (self.verify_bundle_button, self._verify_bundle_prompt)]:
            button.setEnabled(False)
            button.clicked.connect(lambda checked=False, cb=callback: self._safe(cb))
            export_row.addWidget(button)
        export_row.addWidget(QLabel("Native compatibility: Unknown"))
        self.actions.currentIndexChanged.connect(self._action_changed)
        self.layers.currentIndexChanged.connect(self._fill_pose)
        self.frame.valueChanged.connect(self._sample)
        self._start(lambda: CoreAuthoringSession(client, project, new_inputs), self._opened)

    def _safe(self, method):
        try:
            method()
        except Exception as exc:
            self.status.setText("Rejected: " + str(exc))

    def _start(self, operation, callback):
        if self.job is not None and self.job.isRunning():
            return
        self.panel.setEnabled(False)
        self.status.setText("Core operation…")
        self._callback = callback
        self._failed = True
        self._result = None
        job = _Job(operation, self)
        self.job = job
        job.value.connect(self._success)
        job.error.connect(self._failure)
        job.finished.connect(self._finished)
        job.start()

    def _success(self, result):
        self._result = result
        self._failed = False

    def _failure(self, reason):
        self._failed = True
        self.status.setText("Rejected: " + reason)

    def _finished(self):
        callback = self._callback
        failed = getattr(self, "_failed", True)
        result = getattr(self, "_result", None)
        self.job.deleteLater()
        self.job = None
        self.panel.setEnabled(self.session is not None)
        if not failed:
            self.status.setText("Core operation passed · experimental")
            self._safe(lambda: callback(result))

    def _opened(self, session):
        self.session = session
        self.preflight_button.setEnabled(session.preflight_enabled)
        self.export_button.setEnabled(session.preflight_enabled)
        self.verify_bundle_button.setEnabled(session.bundle_verify_enabled)
        self.atlas_edit_button.setEnabled(session.atlas_enabled)
        self.timeline.batch_enabled = "shift-keys" in session.edit_capabilities
        self.view.translation_enabled = "translate-world" in session.edit_capabilities
        self.view.transform_enabled = "transform-world" in session.edit_capabilities
        self.canvas_mode.setEnabled(self.view.transform_enabled)
        self._key_selection_changed(0)
        self.panel.setEnabled(True)
        self._refresh()

    def _action(self):
        name = self.actions.currentData()
        return next(a for a in self.session.project["Actions"] if a["Name"] == name)

    def _layer(self):
        ident = self.layers.currentData()
        return next((l for l in self._action()["Layers"] if l["Id"] == ident), None)

    def _refresh(self):
        self._refreshing = True
        old = self.actions.currentData()
        self.actions.clear()
        for action in self.session.project["Actions"]:
            self.actions.addItem(action["Name"], action["Name"])
        self.actions.setCurrentIndex(max(0, self.actions.findData(old)))
        self._refreshing = False
        self._action_changed()

    def _action_changed(self, *_):
        if self._refreshing or self.session is None:
            return
        self._stop_play(False)
        self._refreshing = True
        old = self.layers.currentData()
        self.layers.clear()
        action = self._action()
        for layer in action["Layers"]:
            self.layers.addItem(layer["Name"], layer["Id"])
        self.layers.setCurrentIndex(max(0, self.layers.findData(old)))
        self.timeline.replace(action)
        self.frame.setMaximum(action["FrameCount"]-1)
        self.slider.setMaximum(action["FrameCount"]-1)
        maximum = action["FrameCount"]-1
        full_range = self.range_start.value() == 0 and self.range_end.value() == self.range_end.maximum()
        self.range_start.setRange(0, maximum)
        self.range_end.setRange(0, maximum)
        if self._range_action != action["Name"] or full_range:
            self.range_start.setValue(0)
            self.range_end.setValue(maximum)
        elif self.range_start.value() > self.range_end.value():
            self.range_start.setValue(self.range_end.value())
        self._range_action = action["Name"]
        self._refreshing = False
        self._sample()

    def _sample(self, *_):
        if self._refreshing or self.session is None:
            return
        self._stop_play(False)
        action, frame = self.actions.currentData(), self.frame.value()
        onion = self.onion.isChecked()
        def prepare():
            sample = self.session.sample(action, frame)
            frames = self.session.preview_frames(action) if onion else None
            return sample, frames
        self._start(prepare, self._show_preview)

    def _show_preview(self, result):
        sample, self._preview_action = result
        self._show_sample(sample)

    def _ghosts(self, frame, frames):
        if frames is None or not self.onion.isChecked():
            return []
        return [(frames[i], (.22 if i < frame else .12)/abs(i-frame))
                for i in range(max(0,frame-self.ghost_count.value()), min(len(frames),frame+self.ghost_count.value()+1))
                if i != frame]

    def _show_sample(self, sample):
        self.sample_data = sample
        previous_bounds = self.scene.sceneRect()
        self._refreshing = True
        try:
            render_sample(self.scene, sample, ghosts=self._ghosts(sample["frame"], self._preview_action))
        finally:
            self._refreshing = False
        action = sample["action"]
        has_draws = bool(sample["draws"])
        if self._camera_action != action or (has_draws and not self._camera_has_draws):
            self.view.fit_content()
        else:
            self.scene.setSceneRect(previous_bounds.united(self.scene.sceneRect()))
        self._camera_action, self._camera_has_draws = action, has_draws
        self._fill_pose()
        self.status.setText(f"Frame {sample['frame']} · {len(sample['draws'])} draws · native compatibility Unknown")
        self.setWindowTitle("BILE Studio Core · sprite authoring" + (" *" if self.session.dirty else ""))

    def _fill_pose(self, *_):
        if self._refreshing or self.session is None or self.sample_data is None:
            return
        layer = self._layer()
        self.timeline.sync(self.layers.currentData(), self.frame.value())
        self.view.active_id = self.layers.currentData()
        self.view.viewport().update()
        current = self.sprite.currentText()
        self.sprite.clear()
        self.sprite.addItems([s["name"] for s in self.sample_data["sprites"]])
        self.sprite.setCurrentIndex(max(0, self.sprite.findText(current)))
        self.parent_layer.clear()
        self.parent_layer.addItem("(none)", None)
        for other in self._action()["Layers"]:
            if layer is None or other["Id"] != layer["Id"]:
                self.parent_layer.addItem(other["Name"], other["Id"])
        self.keys.clear()
        self.keys.addItem("Jump to key", None)
        if layer is None:
            return
        for key in layer["Keys"]:
            self.keys.addItem(str(key["Frame"]), key["Frame"])
        self.parent_layer.setCurrentIndex(max(0, self.parent_layer.findData(layer["ParentId"])))
        pose = next((p["pose"] for p in self.sample_data["poses"] if p["id"] == layer["Id"]), None)
        if pose is not None:
            self.sprite.setCurrentText(pose["Sprite"])
            for field, entry in self.values.items():
                entry.setText(str(pose[field]))
            self.visible.setCurrentIndex(not pose["Visible"])
            self.draw.setCurrentIndex(not pose["DrawEnabled"])
        self.interpolation.setCurrentIndex(int(any(k["Frame"] == self.frame.value() and k["Interpolate"] for k in layer["Keys"])))

    def _select_draw(self):
        if self._refreshing or self.timer.isActive() or self.job is not None:
            return
        items = self.scene.selectedItems()
        if items:
            index = self.layers.findData(items[0].data(0))
            if index >= 0:
                self.layers.setCurrentIndex(index)

    def _track_navigate(self, ident, frame):
        if self.job is not None or self.session is None:
            return
        self._stop_play(False)
        self._refreshing = True
        try:
            self.layers.setCurrentIndex(self.layers.findData(ident))
            self.frame.setValue(frame)
        finally:
            self._refreshing = False
        self._sample()

    def _track_move(self, ident, source, target):
        if self.job is not None or self.session is None:
            return
        if self.timer.isActive():
            self.status.setText("Stop playback before editing.")
            return
        action = self.actions.currentData()
        def moved(status):
            self._recovery_done(status)
            self._refreshing = True
            try:
                self.layers.setCurrentIndex(self.layers.findData(ident))
                self.frame.setValue(target)
            finally:
                self._refreshing = False
            self._refresh()
        def move():
            self.session.edit([dict(kind="move-key", action=action, layer=ident, frame=source, target=target)])
            return self.session.checkpoint()
        self._start(move, moved)

    def _key_selection_changed(self, count):
        capable = self.session is not None and "paste-keys" in self.session.edit_capabilities
        self.copy_keys_button.setEnabled(capable and count > 0)
        self.paste_keys_button.setEnabled(capable and self._key_clipboard is not None)
        self.delete_keys_button.setEnabled(self.session is not None and "delete-keys" in self.session.edit_capabilities and count > 0)
        if not self.timeline.batch_enabled:
            self.group_status.setText("Group editing requires a newer core SDK.")
            self.shift_button.setEnabled(False)
            return
        self.group_status.setText(f"{count} selected keys · Ctrl-click to toggle")
        self.shift_button.setEnabled(count > 0)

    def _copy_keys(self):
        if self.job is not None or self.session is None or self.timer.isActive():
            return
        if "paste-keys" not in self.session.edit_capabilities:
            return
        selected = self.timeline.selected_keys()
        if not selected:
            return
        start = min(frame for _, frame in selected)
        action = self._action()
        layers = {layer["Id"]: layer for layer in action["Layers"]}
        keys = []
        for ident, frame in selected:
            key = next(k for k in layers[ident]["Keys"] if k["Frame"] == frame)
            keys.append(dict(layer=ident, offset=frame-start, pose=key["Pose"], interpolate=key["Interpolate"]))
        self._key_clipboard = (action["Name"], keys)
        self.paste_keys_button.setEnabled(True)
        self.status.setText(f"Copied {len(keys)} keys · paste at playhead")

    def _paste_keys(self):
        if self.job is not None or self.session is None or self.timer.isActive() or self._key_clipboard is None:
            return
        if "paste-keys" not in self.session.edit_capabilities:
            return
        action, keys = self._key_clipboard
        if action != self.actions.currentData():
            raise ValueError("Paste into the original action; layer identities must match.")
        self._edit(dict(kind="paste-keys", action=action, start=self.frame.value(), keys=keys))

    def _delete_selected_keys(self):
        if self.job is not None or self.session is None or self.timer.isActive():
            return
        if "delete-keys" not in self.session.edit_capabilities:
            return
        selected = self.timeline.selected_keys()
        if not selected:
            return
        self._edit(dict(kind="delete-keys", action=self.actions.currentData(),
                        selection=[dict(layer=ident, frame=frame) for ident, frame in selected]))

    def _shift_prompt(self):
        selected = self.timeline.selected_keys()
        if not selected:
            return
        delta, ok = QInputDialog.getInt(self, "Shift keys", "Frame offset", 1, -65534, 65534)
        if ok and delta:
            self._shift_keys(selected, delta)

    def _shift_keys(self, selected, delta):
        if self.job is not None or self.session is None or not self.timeline.batch_enabled:
            return
        if self.timer.isActive():
            self.status.setText("Stop playback before editing.")
            return
        self._edit(dict(kind="shift-keys", action=self.actions.currentData(), delta=delta,
                        selection=[dict(layer=ident, frame=frame) for ident, frame in selected]))

    def _translate_world(self, ident, dx, dy):
        if self.job is not None or self.session is None or "translate-world" not in self.session.edit_capabilities:
            return
        if self.timer.isActive():
            self.status.setText("Stop playback before editing.")
            return
        self.layers.setCurrentIndex(self.layers.findData(ident))
        self._edit(dict(kind="translate-world", action=self.actions.currentData(),
                        layer=ident, frame=self.frame.value(), dx=dx, dy=dy))

    def _transform_world(self, ident, degrees, factor):
        if self.job is not None or self.session is None or not self.view.transform_enabled:
            return
        if self.timer.isActive():
            self.status.setText("Stop playback before editing.")
            return
        self._edit(dict(kind="transform-world", action=self.actions.currentData(),
                        layer=ident, frame=self.frame.value(), degrees=degrees, factor=factor))

    def _preview_options_changed(self, *_):
        if self._refreshing or self.session is None or self.job is not None:
            return
        if self.timer.isActive():
            return
        self._sample()

    def _range_changed(self, *_):
        if self._refreshing:
            return
        if self.range_start.value() > self.range_end.value():
            if self.sender() == self.range_start:
                self.range_end.setValue(self.range_start.value())
            else:
                self.range_start.setValue(self.range_end.value())

    def _seek(self, frame):
        if self.job is not None or self.session is None:
            return
        was_playing = self.timer.isActive()
        self._stop_play(False)
        target = max(0, min(frame,self.frame.maximum()))
        if target != self.frame.value():
            self.frame.setValue(target)
        elif was_playing:
            self._sample()

    def _step(self, delta):
        self._seek(self.frame.value()+delta)

    def _jump_key(self, direction):
        layer = self._layer()
        if layer is None:
            return
        frame = self.frame.value()
        candidates = [k["Frame"] for k in layer["Keys"] if (k["Frame"]-frame)*direction > 0]
        if candidates:
            self._seek(min(candidates) if direction > 0 else max(candidates))

    def _toggle_play(self):
        if self.timer.isActive():
            self._stop_play(True)
            return
        if self.sample_data is None or self.job is not None:
            return
        action = self.actions.currentData()
        self._start(lambda: self.session.preview_frames(action), self._begin_play)

    def _begin_play(self, frames):
        self.play_frames = frames
        self.play_atlas = Image.open(io.BytesIO(verified_atlas_bytes(self.sample_data))).convert("RGBA")
        self.play_cache.clear()
        self.play.setText("Stop")
        self.view.active_id = None
        self.timer.setInterval(round(1000/self.speed.currentData()))
        if not self.range_start.value() <= self.frame.value() <= self.range_end.value():
            self._draw_play_frame(self.range_start.value())
        self.timer.start()

    def _draw_play_frame(self, frame):
        self._refreshing = True
        try:
            self.frame.setValue(frame)
            self.timeline.sync(self.layers.currentData(), frame)
            sample = {**self.sample_data, "frame": frame, "draws": self.play_frames[frame], "poses": []}
            bounds = self.scene.sceneRect()
            render_sample(self.scene, sample, self.play_atlas, self.play_cache,
                          ghosts=self._ghosts(frame, self.play_frames))
            self.scene.setSceneRect(bounds.united(self.scene.sceneRect()))
            self.status.setText(f"Playback · {frame} · range {self.range_start.value()}–{self.range_end.value()} · {self.speed.currentData()} preview FPS")
        finally:
            self._refreshing = False

    def _tick(self):
        try:
            start, end = self.range_start.value(), self.range_end.value()
            frame = self.frame.value()+1
            if not start <= frame <= end:
                if self.frame.value() >= end and not self.loop.isChecked():
                    self._stop_play(True)
                    return
                frame = start
            self._draw_play_frame(frame)
        except Exception as exc:
            self._stop_play(False)
            self.status.setText("Preview rejected: " + str(exc))

    def _stop_play(self, refresh):
        was_playing = self.timer.isActive()
        self.timer.stop()
        self.play.setText("Play")
        self.play_frames = self.play_atlas = None
        self.play_cache.clear()
        if was_playing and refresh:
            self._sample()

    def _browse_atlas(self):
        if self.sample_data is None or self.timer.isActive():
            raise ValueError("Stop playback and sample a frame first.")
        picker = AtlasPicker(self.sample_data, self.sprite.currentText(), self)
        if picker.exec() == QDialog.DialogCode.Accepted and picker.chosen:
            self.sprite.setCurrentText(picker.chosen)

    def _edit_atlas_prompt(self):
        if self.timer.isActive():
            raise ValueError("Stop playback before atlas editing.")
        names, _ = QFileDialog.getOpenFileNames(self, "Select static PNGs (normalize to RGBA8)", "", "PNG (*.png)")
        if not names:
            return
        images = [Path(name) for name in names]
        existing = {sprite["name"] for sprite in self.sample_data["sprites"]}
        replace = any(image.stem in existing for image in images)
        if replace and QMessageBox.question(self, "Replace existing sprites?",
                "Matching filenames replace sprite pixels in a new atlas. Original files remain untouched.",
                QMessageBox.StandardButton.Yes | QMessageBox.StandardButton.No,
                QMessageBox.StandardButton.No) != QMessageBox.StandardButton.Yes:
            return
        self._edit_atlas(images, replace)

    def _edit_atlas(self, images, replace=False):
        if self.timer.isActive():
            raise ValueError("Stop playback before atlas editing.")
        def update():
            self.session.edit_atlas(images, replace)
            return self.session.checkpoint()
        self._start(update, self._edit_done)

    def enable_recovery(self):
        if self.timer.isActive():
            raise ValueError("Stop playback before configuring recovery.")
        directory = QFileDialog.getExistingDirectory(self, "Select private recovery folder (up to 20 full archives)")
        if directory:
            self._start(lambda: self.session.enable_recovery(Path(directory)), self._recovery_done)

    def disable_recovery(self):
        self.session.disable_recovery()
        self._recovery_done(self.session.recovery_status)

    def _recovery_done(self, status):
        self.recovery_status.setText(status)

    def _preflight(self):
        if self.session is None or not self.session.preflight_enabled or self.job is not None:
            return
        self._stop_play(False)
        self._start(self.session.preflight, self._show_preflight)

    def _show_preflight(self, report):
        dialog = QDialog(self)
        dialog.setWindowTitle("Project check")
        dialog.resize(680, 450)
        layout = QVBoxLayout(dialog)
        view = QTextEdit()
        view.setReadOnly(True)
        atlas = report["atlas"]
        lines = [f"Authoring validation: {report['authoringValidation']}",
                 "Native compatibility: Unknown; exact donor/profile required for experimental BIN/ZIP.",
                 f"Atlas: {atlas['width']} × {atlas['height']}, {atlas['sprites']} sprites · 24 FPS", ""]
        for a in report["actions"]:
            lines.append(f"{a['name']}: {a['frames']} frames, {a['layers']} layers, {a['keys']} keys, {a['draws']} draws")
            if a["emptyFrames"]:
                lines.append(f"  Warning: {a['emptyFrames']} empty frames; first at {a['firstEmptyFrame']}")
        view.setPlainText("\n".join(lines))
        layout.addWidget(view)
        close = QPushButton("Close")
        close.clicked.connect(dialog.accept)
        layout.addWidget(close)
        self.status.setText("Project check passed · native compatibility Unknown")
        dialog.exec()

    def _verify_bundle_prompt(self):
        if self.session is None or not self.session.bundle_verify_enabled or self.job is not None:
            return
        self._stop_play(False)
        path, _ = QFileDialog.getOpenFileName(self, "Existing research bundle", "", "ZIP (*.zip)")
        if path:
            self._start(lambda: self.session.client.verify_bundle(Path(path)),
                        lambda report: self.status.setText(f"Bundle {report['resource']}: 4 files verified; native compatibility Unknown"))

    def _export_prompt(self):
        if self.session is None or not self.session.preflight_enabled or self.job is not None:
            return
        self._stop_play(False)
        labels = ["Research plan (JSON)", "Experimental BILE (BIN)", "Experimental resource bundle (ZIP)"]
        choice, ok = QInputDialog.getItem(self, "Export current snapshot", "Output type", labels, 0, False)
        if not ok:
            return
        command, suffix = [("sprite-plan", ".json"), ("sprite-bin", ".bin"), ("sprite-zip", ".zip")][labels.index(choice)]
        donor = None
        if command != "sprite-plan":
            if QMessageBox.question(self, "Experimental export", "Native compatibility is Unknown. Keep original-derived files private. Export a new isolated candidate?") != QMessageBox.StandardButton.Yes:
                return
            path, _ = QFileDialog.getOpenFileName(self, "Exact external donor/profile", "", "Donor/profile (*.bin *.json)")
            if not path:
                return
            donor = Path(path)
        target, _ = QFileDialog.getSaveFileName(self, "New output file", "", f"Output (*{suffix})")
        if target:
            self._export_snapshot(command, Path(target), donor)

    def _export_snapshot(self, command, output, donor=None):
        self._start(lambda: self.session.export(command, output, donor),
                    lambda result: self.status.setText(result))

    def _edit(self, op):
        if self.timer.isActive():
            raise ValueError("Stop playback before editing.")
        def edit():
            self.session.edit([op])
            return self.session.checkpoint()
        self._start(edit, self._edit_done)

    def _edit_done(self, status):
        self._recovery_done(status)
        self._refresh()

    def _action_op(self, kind, **fields):
        self._edit(dict(kind=kind, action=self.actions.currentData(), **fields))

    def _layer_op(self, kind, **fields):
        layer = self._layer()
        if layer is None:
            raise ValueError("Select a layer.")
        self._action_op(kind, layer=layer["Id"], **fields)

    def add_action(self):
        name, ok = QInputDialog.getText(self, "Add action", "Name")
        if ok:
            self._edit(dict(kind="add-action", name=name, frames=24, donor=148))

    def clone_action(self):
        self._action_op("duplicate-action")

    def delete_action(self):
        self._action_op("delete-action")

    def update_action(self):
        a = self._action()
        name, ok = QInputDialog.getText(self, "Action", "Name", text=a["Name"])
        if not ok:
            return
        frames, ok = QInputDialog.getInt(self, "Action", "Frames", a["FrameCount"], 1, 65535)
        if not ok:
            return
        donor, ok = QInputDialog.getItem(self, "Action", "Root donor", ["148","149","150","151"], a["RootDonorIndex"]-148, False)
        if ok:
            self._action_op("update-action", name=name, frames=frames, donor=int(donor))

    def add_layer(self):
        self._action_op("add-layer", sprite=self.sprite.currentText(), frame=self.frame.value(), id=str(uuid.uuid4()))

    def clone_layer(self):
        self._layer_op("duplicate-layer", id=str(uuid.uuid4()))

    def delete_layer(self):
        self._layer_op("delete-layer")

    def move_layer(self, delta):
        self._layer_op("move-layer", delta=delta)

    def update_layer(self):
        layer = self._layer()
        if layer is None:
            return
        name, ok = QInputDialog.getText(self, "Layer", "Name", text=layer["Name"])
        if ok:
            self._layer_op("update-layer", name=name, parent=self.parent_layer.currentData())

    def set_key(self):
        pose = {key: (int(entry.text()) if key == "Colour" else float(entry.text())) for key, entry in self.values.items()}
        pose.update(Sprite=self.sprite.currentText(), Visible=self.visible.currentIndex()==0, DrawEnabled=self.draw.currentIndex()==0)
        self._layer_op("set-key", frame=self.frame.value(), pose=pose, interpolate=self.interpolation.currentIndex()==1)

    def delete_key(self):
        self._layer_op("delete-key", frame=self.frame.value())

    def move_key(self):
        target, ok = QInputDialog.getInt(self, "Move key", "Target frame", self.frame.value(), 0, self.frame.maximum())
        if ok:
            self._layer_op("move-key", frame=self.frame.value(), target=target)

    def frame_edit(self, insert):
        self._action_op("insert-frame" if insert else "delete-frame", frame=self.frame.value())

    def undo(self):
        self._stop_play(False)
        def undo():
            self.session.undo()
            return self.session.checkpoint()
        self._start(undo, self._edit_done)

    def redo(self):
        self._stop_play(False)
        def redo():
            self.session.redo()
            return self.session.checkpoint()
        self._start(redo, self._edit_done)

    def save_portable(self):
        if self.timer.isActive():
            raise ValueError("Stop playback before saving.")
        path, _ = QFileDialog.getSaveFileName(self, "Save portable project", "", "Portable project (*.wc4anim.zip)")
        if path:
            if not path.lower().endswith(".wc4anim.zip"):
                path += ".wc4anim.zip"
            self._start(lambda: self.session.save_portable(Path(path)), self._saved)

    def _saved(self, _):
        self.status.setText("Saved new project.")
        self.setWindowTitle("BILE Studio Core · sprite authoring")

    def save_as(self):
        if self.timer.isActive():
            raise ValueError("Stop playback before saving.")
        if self.session.needs_portable_save:
            return self.save_portable()
        path, _ = QFileDialog.getSaveFileName(self, "Save new project", "", "Authoring project (*.wc4anim.json)")
        if path:
            self._start(lambda: self.session.save_as(Path(path)), self._saved)

    def closeEvent(self, event):
        if self.job is not None:
            event.ignore()
        else:
            super().closeEvent(event)

    def done(self, result):
        if self.job is not None:
            return
        if self.session is not None and self.session.dirty:
            if QMessageBox.question(self, "Unsaved edits", "Discard unsaved changes?", QMessageBox.StandardButton.Discard | QMessageBox.StandardButton.Cancel, QMessageBox.StandardButton.Cancel) != QMessageBox.StandardButton.Discard:
                return
        self._stop_play(False)
        if self.session is not None:
            self.session.close()
            self.session = None
        super().done(result)


def open_core_visual(parent, create=False):
    executable = configured_core_executable()
    if not executable:
        executable, _ = QFileDialog.getOpenFileName(
            parent, "Select trusted Core CLI", "", "BILE Studio CLI (WC4.AnimationStudio.Cli.exe WC4.AnimationStudio.Cli WC4.AnimationStudio.Cli.dll)"
        )
    if not executable:
        return
    try:
        client = AnimationCoreClient(Path(executable))
    except (OSError, CoreBridgeError) as exc:
        QMessageBox.warning(parent, "BILE Studio Core", str(exc))
        return
    if create:
        images, _ = QFileDialog.getOpenFileNames(parent, "Select static PNGs (normalize to RGBA8)", "", "PNG (*.png)")
        if images:
            CoreVisualDialog(client, None, parent, [Path(x) for x in images]).exec()
        return
    project, _ = QFileDialog.getOpenFileName(parent, "Select authoring project", "", "Animation projects (*.wc4anim.json *.wc4anim.zip)")
    if project:
        CoreVisualDialog(client, Path(project), parent).exec()
