from __future__ import annotations
import base64
import hashlib
import json
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))
from bile_workbench.core_bridge import AnimationCoreClient, CoreBridgeError, SCHEMA, PROJECT_SCHEMA, DONOR_SHA256, COMMANDS


class CoreBridgeTests(unittest.TestCase):
    def test_authoring_session_canonicalizes_temporary_root(self):
        from types import SimpleNamespace
        from unittest.mock import Mock
        from bile_workbench.core_authoring_session import CoreAuthoringSession

        with tempfile.TemporaryDirectory() as tmp:
            base = Path(tmp).resolve()
            scratch = base / "scratch"
            scratch.mkdir()
            alias = base / "hop" / ".." / "scratch"
            (base / "hop").mkdir()
            self.assertNotEqual(alias, scratch)
            source = base / "source.wc4anim.json"
            source.touch()
            temp = SimpleNamespace(name=str(alias), cleanup=Mock())
            client = Mock()
            client.probe.return_value = {"commands": []}

            def save_snapshot(_source, snapshot):
                snapshot.write_text(json.dumps({
                    "AtlasXml": str(scratch / "atlas.xml"),
                    "AtlasPng": str(scratch / "atlas.png"),
                }), encoding="utf-8")

            client.save_as.side_effect = save_snapshot
            with patch("bile_workbench.core_authoring_session.tempfile.TemporaryDirectory", return_value=temp):
                session = CoreAuthoringSession(client, source)
            try:
                with self.assertRaisesRegex(CoreBridgeError, "persistent export"):
                    session.export("sprite-plan", alias / "plan.json")
                with self.assertRaisesRegex(CoreBridgeError, "persistent recovery"):
                    session.enable_recovery(alias)
                self.assertTrue(session.needs_portable_save)
                with self.assertRaisesRegex(CoreBridgeError, "portable archive"):
                    session.save_as(base / "dangling.wc4anim.json")
                client.preflight.assert_not_called()
                client.execute.assert_not_called()
                client.pack_project.assert_not_called()

                # An authored snapshot using assets outside scratch is not
                # forced into a portable archive, even when paths share a prefix.
                sibling = scratch.with_name("scratch-persistent")
                save_snapshot_data = {
                    "AtlasXml": str(sibling / "atlas.xml"),
                    "AtlasPng": str(sibling / "atlas.png"),
                }
                session.current.write_text(json.dumps(save_snapshot_data), encoding="utf-8")
                self.assertFalse(session.needs_portable_save)
            finally:
                session.close()
            temp.cleanup.assert_called_once_with()

    def test_core_dialog_prefills_explicit_cli(self):
        from PySide6.QtWidgets import QApplication
        from bile_workbench.ui_core_bridge import AnimationCoreDialog

        app = QApplication.instance() or QApplication([])
        cli = str(Path("built-cli") / "WC4.AnimationStudio.Cli.exe")
        with patch.dict(os.environ, {"BILE_CORE_CLI": cli}):
            dialog = AnimationCoreDialog()
            try:
                self.assertEqual(dialog.exe.text(), cli)
            finally:
                dialog.close()
                app.processEvents()

    def test_protocol_and_no_overwrite(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            exe = root / "WC4.AnimationStudio.Cli.exe"
            exe.touch()
            client = AnimationCoreClient(exe)
            project = root / "test.wc4anim.json"
            project.touch()
            output = root / "plan.json"
            output.write_text("preserve")
            info = dict(schema=SCHEMA, projectSchema=PROJECT_SCHEMA, donorSha256=DONOR_SHA256,
                        nativeCompatibility="Unknown", commands=list(COMMANDS))
            with patch.object(client, "_run", return_value=json.dumps(info)) as run:
                with self.assertRaises(CoreBridgeError):
                    client.execute("sprite-plan", project, output)
                run.assert_called_once_with("sprite-api")
            self.assertEqual(output.read_text(), "preserve")
            with patch.object(client, "_run", return_value=json.dumps({**info, "schema": "other"})):
                with self.assertRaises(CoreBridgeError):
                    client.probe()

    def test_track_timeline_mouse_navigation_and_drag(self):
        from PySide6.QtWidgets import QApplication
        from PySide6.QtCore import Qt
        from PySide6.QtTest import QTest
        from bile_workbench.ui_core_timeline import CoreTrackTimeline
        app = QApplication.instance() or QApplication([])
        view = CoreTrackTimeline()
        view.resize(640, 220)
        view.replace({"FrameCount": 65535, "Layers": [
            {"Id": "body", "Name": "Body", "Keys": [{"Frame": 1, "Interpolate": True}]},
            {"Id": "turret", "Name": "Turret", "Keys": [{"Frame": 0}]}
        ]})
        view.show()
        app.processEvents()
        try:
            events = []
            view.navigate.connect(lambda layer, frame: events.append(("navigate", layer, frame)))
            view.move_key.connect(lambda layer, start, end: events.append(("move", layer, start, end)))
            center = lambda row, col: view.visualRect(view.tracks.index(row, col)).center()
            QTest.mouseClick(view.viewport(), Qt.MouseButton.LeftButton, pos=center(1, 3))
            self.assertEqual(events[-1], ("navigate", "turret", 3))
            QTest.mousePress(view.viewport(), Qt.MouseButton.LeftButton, pos=center(0, 1))
            QTest.mouseMove(view.viewport(), center(0, 4))
            QTest.mouseRelease(view.viewport(), Qt.MouseButton.LeftButton, pos=center(0, 4))
            self.assertEqual(events[-1], ("move", "body", 1, 4))
            self.assertIn(1, view.tracks.key_sets[0])  # UI never mutates source
            view.sync("body", 65534)
            self.assertEqual(view.currentIndex().column(), 65534)
            self.assertEqual(view.tracks.playhead, 65534)
        finally:
            view.close()

    def test_track_group_selection_and_canvas_drag_intents(self):
        from PySide6.QtWidgets import QApplication, QGraphicsScene
        from PySide6.QtCore import Qt, QPoint
        from PySide6.QtGui import QPixmap
        from PySide6.QtTest import QTest
        from bile_workbench.ui_core_timeline import CoreTrackTimeline
        from bile_workbench.ui_core_authoring import CoreCanvas
        app = QApplication.instance() or QApplication([])
        track = CoreTrackTimeline()
        track.batch_enabled = True
        track.resize(640, 220)
        track.replace({"FrameCount": 16, "Layers": [
            {"Id": "a", "Name": "Body", "Keys": [{"Frame": 1}]},
            {"Id": "b", "Name": "Turret", "Keys": [{"Frame": 2}]}
        ]})
        track.show()
        scene = QGraphicsScene()
        pixmap = QPixmap(30, 30)
        pixmap.fill(Qt.GlobalColor.red)
        item = scene.addPixmap(pixmap)
        item.setData(0, "a")
        canvas = CoreCanvas(scene)
        canvas.translation_enabled = True
        canvas.resize(400, 240)
        canvas.show()
        app.processEvents()
        try:
            center = lambda row, col: track.visualRect(track.tracks.index(row, col)).center()
            for row, col in [(0, 1), (1, 2)]:
                QTest.mouseClick(track.viewport(), Qt.MouseButton.LeftButton, Qt.KeyboardModifier.ControlModifier, pos=center(row, col))
            self.assertEqual(track.selected_keys(), [("a", 1), ("b", 2)])
            events = []
            track.shift_keys.connect(lambda keys, delta: events.append((keys, delta)))
            QTest.mousePress(track.viewport(), Qt.MouseButton.LeftButton, pos=center(0, 1))
            QTest.mouseMove(track.viewport(), center(0, 4))
            QTest.mouseRelease(track.viewport(), Qt.MouseButton.LeftButton, pos=center(0, 4))
            self.assertEqual(events, [([("a", 1), ("b", 2)], 3)])
            self.assertIn(1, track.tracks.key_sets[0])
            intents = []
            canvas.translate.connect(lambda ident, dx, dy: intents.append((ident, dx, dy)))
            start = canvas.mapFromScene(15, 15)
            end = start + QPoint(12, -7)
            QTest.mousePress(canvas.viewport(), Qt.MouseButton.LeftButton, pos=start)
            QTest.mouseMove(canvas.viewport(), end)
            QTest.mouseRelease(canvas.viewport(), Qt.MouseButton.LeftButton, pos=end)
            self.assertEqual(intents, [("a", 12.0, -7.0)])
            self.assertEqual(item.pos().x(), 0)
        finally:
            track.close()
            canvas.close()

    def test_static_png_import_normalization(self):
        from PIL import Image
        from bile_workbench.core_authoring_session import prepared_sprite_pngs
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            rgb = root / "rgb.png"
            palette = root / "palette.png"
            Image.new("RGB", (2,3), (5,6,7)).save(rgb)
            indexed = Image.new("P", (2,2), 1)
            indexed.putpalette([0,0,0, 2,3,4] + [0]*762)
            indexed.save(palette, transparency=1)
            before = [p.read_bytes() for p in (rgb,palette)]
            with prepared_sprite_pngs([rgb,palette], root) as converted:
                self.assertEqual([p.name for p in converted], ["rgb.png","palette.png"])
                self.assertEqual(Image.open(converted[0]).getpixel((0,0)), (5,6,7,255))
                self.assertEqual(Image.open(converted[1]).getpixel((0,0)), (2,3,4,0))
                scratch = converted[0].parent
            self.assertFalse(scratch.exists())
            self.assertEqual([p.read_bytes() for p in (rgb,palette)], before)
            with self.assertRaises(CoreBridgeError):
                with prepared_sprite_pngs([rgb,rgb], root):
                    pass
            deep = root / "deep.png"
            Image.new("I;16", (1,1), 1000).save(deep)
            with self.assertRaises(CoreBridgeError):
                with prepared_sprite_pngs([deep], root):
                    pass

    def test_canvas_rotation_and_scale_handle_mouse_intents(self):
        from PySide6.QtWidgets import QApplication, QGraphicsScene
        from PySide6.QtCore import Qt, QPointF
        from PySide6.QtGui import QPixmap
        from PySide6.QtTest import QTest
        from bile_workbench.ui_core_authoring import CoreCanvas
        app = QApplication.instance() or QApplication([])
        scene = QGraphicsScene()
        pixmap = QPixmap(40,40)
        pixmap.fill(Qt.GlobalColor.red)
        item = scene.addPixmap(pixmap)
        item.setData(0, "body")
        item.setData(1, QPointF(0,0))
        canvas = CoreCanvas(scene)
        canvas.transform_enabled = True
        canvas.active_id = "body"
        canvas.resize(500,400)
        scene.setSceneRect(-150,-150,300,300)
        canvas.show()
        app.processEvents()
        try:
            anchor, scale, rotate = canvas._handles(item)
            self.assertEqual(anchor,QPointF(0,0))
            self.assertGreater(scale.x(),0)
            events = []
            canvas.transform_world.connect(lambda *args: events.append(args))
            def drag(a,b):
                start,end = canvas.mapFromScene(a),canvas.mapFromScene(b)
                QTest.mousePress(canvas.viewport(), Qt.MouseButton.LeftButton, pos=start)
                QTest.mouseMove(canvas.viewport(),end)
                QTest.mouseRelease(canvas.viewport(), Qt.MouseButton.LeftButton, pos=end)
            drag(rotate, QPointF(-rotate.y(),0))
            self.assertEqual(events[-1][0],"body")
            self.assertAlmostEqual(events[-1][1],90,delta=2)
            self.assertEqual(events[-1][2],1)
            drag(scale, scale*2)
            self.assertEqual(events[-1][1],0)
            self.assertAlmostEqual(events[-1][2],2,delta=.04)
            self.assertEqual(item.pos(),QPointF(0,0))
        finally:
            canvas.close()

    @unittest.skipUnless(os.environ.get("WC4_ANIMATION_TEST_CLI"), "Explicit local qualified CLI required")
    def test_snapshot_preflight_and_export(self):
        from PIL import Image
        from bile_workbench.core_authoring_session import CoreAuthoringSession
        client = AnimationCoreClient(Path(os.environ["WC4_ANIMATION_TEST_CLI"]))
        if "sprite-preflight" not in client.probe()["commands"]:
            self.skipTest("Preflight capability unavailable")
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            png = root / "body.png"
            Image.new("RGBA", (2, 2), (1, 2, 3, 255)).save(png)
            session = CoreAuthoringSession(client, None, [png])
            try:
                report = session.preflight()
                self.assertEqual(report["nativeCompatibility"], "Unknown")
                self.assertEqual(report["actions"][0]["emptyFrames"], 24)
                output = root / "plan.json"
                result = session.export("sprite-plan", output)
                self.assertIn("SHA-256", result)
                self.assertTrue(session.dirty)
                before = output.read_bytes()
                with self.assertRaises(CoreBridgeError):
                    session.export("sprite-plan", output)
                self.assertEqual(output.read_bytes(), before)
                with self.assertRaises(CoreBridgeError):
                    session.export("sprite-plan", session.root / "ephemeral.json")
                donor_path = os.environ.get("WC4_ANIMATION_TEST_DONOR")
                if donor_path:
                    import uuid, zipfile
                    session.edit([dict(kind="add-layer", action="action", sprite="body", frame=0, id=str(uuid.uuid4()))])
                    donor = Path(donor_path)
                    binary, bundle = root / "snapshot.bin", root / "snapshot.zip"
                    session.export("sprite-bin", binary, donor)
                    session.export("sprite-zip", bundle, donor)
                    with zipfile.ZipFile(bundle) as z:
                        self.assertEqual(z.read("atlas.bin"), binary.read_bytes())
                        self.assertEqual(json.loads(z.read("research-manifest.json"))["nativeCompatibility"], "Unknown")
                    self.assertTrue(session.dirty)
                    if session.bundle_verify_enabled:
                        self.assertEqual(client.verify_bundle(bundle)["verifiedFiles"], 4)
                        tampered = root / "tampered.zip"
                        with zipfile.ZipFile(bundle) as source, zipfile.ZipFile(tampered, "w") as output:
                            for name in source.namelist():
                                data = source.read(name)
                                output.writestr(name, bytes([data[0] ^ 1]) + data[1:] if name == "atlas.bin" else data)
                        with self.assertRaises(CoreBridgeError):
                            client.verify_bundle(tampered)
                link = root / "output-link.json"
                try:
                    link.symlink_to(root / "not-created.json")
                except OSError:
                    pass
                else:
                    with self.assertRaises(CoreBridgeError):
                        session.export("sprite-plan", link)
                    self.assertFalse((root / "not-created.json").exists())
            finally:
                session.close()

    @unittest.skipUnless(os.environ.get("WC4_ANIMATION_TEST_CLI"), "Explicit local qualified CLI required")
    def test_key_clipboard_exact_basis_and_atomic_collision(self):
        import uuid
        from PIL import Image
        from bile_workbench.core_authoring_session import CoreAuthoringSession
        client = AnimationCoreClient(Path(os.environ["WC4_ANIMATION_TEST_CLI"]))
        if "paste-keys" not in client.probe().get("editCapabilities", []):
            self.skipTest("Clipboard capability unavailable")
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            png = root / "body.png"
            Image.new("RGBA", (2, 2), (100, 20, 50, 255)).save(png)
            session = CoreAuthoringSession(client, None, [png])
            try:
                a, b = str(uuid.uuid4()), str(uuid.uuid4())
                session.edit([dict(kind="add-layer", action="action", sprite="body", frame=0, id=a),
                              dict(kind="add-layer", action="action", sprite="body", frame=1, id=b),
                              dict(kind="transform-world", action="action", layer=a, frame=0, degrees=33, factor=1.7)])
                layers = session.project["Actions"][0]["Layers"]
                keys = [dict(layer=l["Id"], offset=l["Keys"][0]["Frame"], pose=l["Keys"][0]["Pose"],
                             interpolate=l["Keys"][0]["Interpolate"]) for l in layers]
                self.assertIsNotNone(keys[0]["pose"]["ImportedBasis"])
                original = session.current
                with self.assertRaises(CoreBridgeError):
                    session.edit([dict(kind="paste-keys", action="action", start=0, keys=keys)])
                self.assertEqual(session.current, original)
                session.edit([dict(kind="paste-keys", action="action", start=5, keys=keys)])
                result = session.project["Actions"][0]["Layers"]
                self.assertEqual([l["Keys"][-1]["Frame"] for l in result], [5,6])
                self.assertEqual([l["Keys"][-1]["Pose"] for l in result], [k["pose"] for k in keys])
                before = session.current
                with self.assertRaises(CoreBridgeError):
                    session.edit([dict(kind="delete-keys", action="action", selection=[
                        dict(layer=a,frame=5), dict(layer=b,frame=1), dict(layer=b,frame=6)])])
                self.assertEqual(session.current, before)
                session.edit([dict(kind="delete-keys", action="action", selection=[dict(layer=a,frame=5),dict(layer=b,frame=6)])])
                self.assertEqual([len(l["Keys"]) for l in session.project["Actions"][0]["Layers"]], [1,1])
                session.undo()
                self.assertEqual(session.current,before)
            finally:
                session.close()

    @unittest.skipUnless(os.environ.get("WC4_ANIMATION_TEST_CLI"), "Explicit local qualified CLI required")
    def test_core_atlas_filters_and_transactional_repack(self):
        import struct, zlib, uuid
        from PIL import Image
        from bile_workbench.core_authoring_session import CoreAuthoringSession
        client = AnimationCoreClient(Path(os.environ["WC4_ANIMATION_TEST_CLI"]))
        if "sprite-atlas" not in client.probe()["commands"]:
            self.skipTest("Core does not advertise atlas editing")
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            # Independent PNG producer exercises all five row filters and transparent RGB.
            width, height = 3, 5
            rows = [bytes((x * 31 + y * 17) % 256 for x in range(width * 4)) for y in range(height)]
            rows[0] = rows[0][:3] + b"\x00" + rows[0][4:]
            def paeth(a, b, c):
                p = a+b-c
                return min((a,b,c), key=lambda x: abs(p-x))
            data = bytearray()
            for y, row in enumerate(rows):
                data.append(y)
                prev = rows[y-1] if y else bytes(len(row))
                for x, v in enumerate(row):
                    a,b,c = (row[x-4] if x >= 4 else 0),prev[x],(prev[x-4] if x >= 4 else 0)
                    pred = (0,a,b,(a+b)//2,paeth(a,b,c))[y]
                    data.append((v-pred)%256)
            def chunk(name, payload):
                return struct.pack(">I",len(payload)) + name + payload + struct.pack(">I",zlib.crc32(name+payload))
            first = root / "body.png"
            first.write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR",struct.pack(">IIBBBBB",width,height,8,6,0,0,0)) +
                              chunk(b"IDAT",zlib.compress(data)) + chunk(b"IEND",b""))
            new = root / "turret.png"
            Image.new("RGBA",(2,3),(22,99,177,200)).save(new)
            replacement = root / "replacement"
            replacement.mkdir()
            second = replacement / "body.png"
            Image.new("RGBA",(4,1),(9,8,7,6)).save(second)
            source_bytes = first.read_bytes()
            def crop(session, name):
                sample = session.sample("action", 0)
                rect = next(r for r in sample["sprites"] if r["name"] == name)
                x,y,w,h = [rect[k] for k in ("x","y","width","height")]
                with Image.open(sample["atlasPng"]) as sheet:
                    return sheet.crop((x,y,x+w,y+h)).tobytes()
            session = CoreAuthoringSession(client, None, [first])
            try:
                self.assertTrue(session.dirty)
                self.assertEqual(crop(session,"body"),b"".join(rows))
                ident = str(uuid.uuid4())
                session.edit([dict(kind="add-layer", action="action", sprite="body", frame=0, id=ident)])
                session.edit_atlas([new])
                self.assertEqual(crop(session,"body"),b"".join(rows))
                self.assertEqual(crop(session,"turret"),Image.open(new).tobytes())
                before = session.current
                with self.assertRaises(CoreBridgeError):
                    session.edit_atlas([second])
                self.assertEqual(before,session.current)
                session.edit_atlas([second],replace=True)
                self.assertEqual(crop(session,"body"),Image.open(second).tobytes())
                self.assertEqual(session.project["Actions"][0]["Layers"][0]["Id"],ident)
                session.undo()
                self.assertEqual(crop(session,"body"),b"".join(rows))
                session.redo()
                self.assertEqual(crop(session,"body"),Image.open(second).tobytes())
                with self.assertRaises(CoreBridgeError):
                    session.save_as(root/"dangling.wc4anim.json")
                archive = root/"final.wc4anim.zip"
                session.save_portable(archive)
                reopened = CoreAuthoringSession(client,archive)
                try:
                    self.assertEqual(crop(reopened,"body"),Image.open(second).tobytes())
                    self.assertEqual(crop(reopened,"turret"),Image.open(new).tobytes())
                finally:
                    reopened.close()
                self.assertEqual(first.read_bytes(),source_bytes)
            finally:
                session.close()

    @unittest.skipUnless(os.environ.get("WC4_ANIMATION_TEST_CLI"), "Explicit local qualified CLI required")
    def test_actual_core_process(self):
        client = AnimationCoreClient(Path(os.environ["WC4_ANIMATION_TEST_CLI"]))
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            png = root / "test.png"
            xml = root / "test.xml"
            png.write_bytes(base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII="))
            xml.write_text('<Texture name="test.png" w="2" h="2"/><Images><Image name="body.png" x="0" y="0" w="2" h="2" refx="0" refy="0"/></Images>')
            sha = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
            project = root / "synthetic.wc4anim.json"
            project.write_text(json.dumps(dict(Schema=PROJECT_SCHEMA, AtlasPng=str(png), AtlasXml=str(xml),
                AtlasPngSha256=sha(png), AtlasXmlSha256=sha(xml),
                Actions=[dict(Name="custom", FrameCount=2, Layers=[dict(Keys=[dict(Frame=0, Pose=dict(Sprite="body"))])])])))
            self.assertIn("1 actions, 2 frames", client.execute("sprite-validate", project))
            plan = root / "plan.json"
            client.execute("sprite-plan", project, plan)
            self.assertEqual(json.loads(plan.read_text())["schema"], "WC4SpriteTimelineResearch/v1")
            donor_path = os.environ.get("WC4_ANIMATION_TEST_DONOR")
            if donor_path:
                donor = Path(donor_path)
                binary, bundle = root / "new.bin", root / "new.zip"
                client.execute("sprite-bin", project, binary, donor)
                client.execute("sprite-zip", project, bundle, donor)
                import zipfile
                with zipfile.ZipFile(bundle) as z:
                    self.assertEqual(z.read("test.bin"), binary.read_bytes())
                    self.assertEqual(json.loads(z.read("research-manifest.json"))["nativeCompatibility"], "Unknown")
                profile = root / "profile.json"
                client.extract_profile(donor, profile)
                profile_bin = root / "profile.bin"
                client.execute("sprite-bin", project, profile_bin, profile)
                self.assertEqual(binary.read_bytes(), profile_bin.read_bytes())
                profile.write_text(profile.read_text() + " ")
                with self.assertRaises(CoreBridgeError):
                    client.execute("sprite-bin", project, root / "bad.bin", profile)
            with self.assertRaises(CoreBridgeError):
                client.execute("sprite-plan", project, plan)
            import uuid
            fresh = root / "fresh.wc4anim.json"
            client.create(xml, png, fresh)
            batch = root / "batch.json"
            edited = root / "edited.wc4anim.json"
            batch.write_text(json.dumps({"schema": "WC4SpriteAuthoringBatch/v1", "operations": [
                {"kind": "add-action", "name": "attack", "frames": 3, "donor": 149},
                {"kind": "add-layer", "action": "attack", "sprite": "body", "frame": 0, "id": str(uuid.uuid4())}
            ]}))
            fresh_hash = sha(fresh)
            client.edit(fresh, batch, edited)
            self.assertIn("2 actions, 27 frames", client.execute("sprite-validate", edited))
            self.assertEqual(fresh_hash, sha(fresh))
            with self.assertRaises(CoreBridgeError):
                client.edit(fresh, batch, edited)
            portable = root / "portable.wc4anim.zip"
            client.pack_project(edited, portable)
            moved = client.unpack_project(portable, root / "moved")
            self.assertEqual(client.sample(edited, "attack", 0)["draws"], client.sample(moved, "attack", 0)["draws"])
            with self.assertRaises(CoreBridgeError):
                client.unpack_project(portable, root / "moved")
            xml.write_text(xml.read_text() + " ")
            with self.assertRaises(CoreBridgeError):
                client.execute("sprite-validate", project)

    @unittest.skipUnless(os.environ.get("WC4_ANIMATION_TEST_CLI"), "Explicit local qualified CLI required")
    def test_visual_authoring_uses_real_core_and_atlas_pixels(self):
        import time
        from PySide6.QtWidgets import QApplication
        from bile_workbench.ui_core_authoring import CoreVisualDialog
        app = QApplication.instance() or QApplication([])
        client = AnimationCoreClient(Path(os.environ["WC4_ANIMATION_TEST_CLI"]))
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            png, xml = root / "test.png", root / "test.xml"
            png.write_bytes(base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEUlEQVR4nGP4z8DwH4QZYAwAR8oH+WdZbrcAAAAASUVORK5CYII="))
            xml.write_text('<Texture name="test.png" w="2" h="2"/><Images><Image name="body.png" x="0" y="0" w="2" h="2" refx="0" refy="0"/></Images>')
            source = root / "source.wc4anim.json"
            client.create(xml, png, source)
            before = source.read_bytes()
            dialog = CoreVisualDialog(client, source)
            def settle():
                deadline = time.monotonic() + 15
                while dialog.job is not None and time.monotonic() < deadline:
                    app.processEvents()
                    time.sleep(0.01)
                app.processEvents()
                self.assertIsNone(dialog.job, "Core job timed out")
                self.assertFalse(dialog.status.text().startswith("Rejected"), dialog.status.text())
            try:
                settle()
                self.assertEqual(dialog.sprite.currentText(), "body")
                dialog.add_layer()
                settle()
                self.assertEqual(len(dialog.scene.items()), 1)
                pixel = dialog.scene.items()[0].pixmap().toImage().pixelColor(0, 0)
                self.assertEqual((pixel.red(), pixel.green(), pixel.blue(), pixel.alpha()), (255, 0, 0, 255))
                dialog.values["X"].setText("10")
                dialog.set_key()
                settle()
                self.assertEqual(dialog.sample_data["draws"][0]["affine"][4], 10)
                dialog.undo()
                settle()
                self.assertEqual(dialog.sample_data["draws"][0]["affine"][4], 0)
                dialog.redo()
                settle()
                self.assertEqual(dialog.sample_data["draws"][0]["affine"][4], 10)
                self.assertEqual(dialog.timeline.tracks.rowCount(), 1)
                self.assertEqual(dialog.timeline.tracks.columnCount(), 24)
                ident = dialog.layers.currentData()
                dialog.scene.items()[0].setSelected(True)
                self.assertEqual(dialog.layers.currentData(), ident)
                dialog.view.scale(1.15, 1.15)
                camera = dialog.view.transform().m11()
                dialog.timeline.navigate.emit(ident, 3)
                settle()
                self.assertEqual(dialog.frame.value(), 3)
                self.assertAlmostEqual(dialog.view.transform().m11(), camera)
                dialog.values["X"].setText("20")
                dialog.set_key()
                settle()
                self.assertIn(3, dialog.timeline.tracks.key_sets[0])
                dialog.timeline.move_key.emit(ident, 3, 5)
                settle()
                self.assertIn(5, dialog.timeline.tracks.key_sets[0])
                self.assertNotIn(3, dialog.timeline.tracks.key_sets[0])
                self.assertEqual(dialog.sample_data["draws"][0]["affine"][4], 20)
                dialog.undo()
                settle()
                self.assertIn(3, dialog.timeline.tracks.key_sets[0])
                dialog.undo()
                settle()
                dialog.timeline.navigate.emit(ident, 0)
                settle()
                self.assertEqual(dialog.sample_data["draws"][0]["affine"][4], 10)
                if "translate-world" in dialog.session.edit_capabilities:
                    dialog.view.translate.emit(ident, 6.0, -2.0)
                    settle()
                    self.assertEqual(dialog.sample_data["draws"][0]["affine"][4:6], [16, -2])
                    dialog.values["X"].setText("25")
                    dialog.timeline.navigate.emit(ident, 3)
                    settle()
                    dialog.values["X"].setText("25")
                    dialog.set_key()
                    settle()
                    dialog.timeline.toggle_key(ident, 0)
                    dialog.timeline.toggle_key(ident, 3)
                    dialog.timeline.shift_keys.emit(dialog.timeline.selected_keys(), 1)
                    settle()
                    self.assertEqual(set(dialog.timeline.tracks.key_sets[0]), {1, 4})
                    dialog.undo()
                    settle()
                    self.assertEqual(set(dialog.timeline.tracks.key_sets[0]), {0, 3})
                    dialog.undo()
                    settle()
                    dialog.undo()
                    settle()
                    dialog.timeline.navigate.emit(ident, 0)
                    settle()
                    self.assertEqual(dialog.sample_data["draws"][0]["affine"][4], 10)
                if "transform-world" in dialog.session.edit_capabilities:
                    self.assertTrue(dialog.view.transform_enabled)
                    dialog.view.transform_world.emit(ident, 90.0, 2.0)
                    settle()
                    affine = dialog.sample_data["draws"][0]["affine"]
                    for actual, expected in zip(affine, [0, 2, -2, 0, 10, 0]):
                        self.assertAlmostEqual(actual,expected,places=5)
                    dialog.undo()
                    settle()
                    self.assertEqual(dialog.sample_data["draws"][0]["affine"], [1,0,0,1,10,0])
                if "paste-keys" in dialog.session.edit_capabilities:
                    dialog.timeline.toggle_key(ident, 0)
                    dialog._copy_keys()
                    self.assertIsNotNone(dialog._key_clipboard)
                    dialog._seek(5)
                    settle()
                    dialog._paste_keys()
                    settle()
                    self.assertEqual(set(dialog.timeline.tracks.key_sets[0]), {0,5})
                    self.assertEqual(dialog.sample_data["draws"][0]["affine"][4], 10)
                    dialog.timeline.toggle_key(ident, 5)
                    dialog._delete_selected_keys()
                    settle()
                    self.assertEqual(set(dialog.timeline.tracks.key_sets[0]), {0})
                    dialog.undo()
                    settle()
                    self.assertEqual(set(dialog.timeline.tracks.key_sets[0]), {0,5})
                    dialog.undo()
                    settle()
                    dialog._seek(0)
                    settle()
                dialog._toggle_play()
                settle()
                self.assertTrue(dialog.timer.isActive())
                dialog._tick()
                self.assertEqual(dialog.frame.value(), 1)
                self.assertEqual(len(dialog.scene.items()), 1)
                dialog._toggle_play()
                settle()
                self.assertFalse(dialog.timer.isActive())
                self.assertEqual(dialog.sample_data["frame"], 1)
                dialog.onion.setChecked(True)
                settle()
                self.assertEqual(len(dialog.scene.items()), 3)
                self.assertEqual(sum(i.data(0) is not None for i in dialog.scene.items()), 1)
                self.assertEqual(sorted(round(i.opacity(),2) for i in dialog.scene.items()), [.12,.22,1.0])
                cached = dialog.session.preview_frames("action")
                self.assertIs(cached, dialog.session.preview_frames("action"))
                dialog.range_start.setValue(2)
                dialog.range_end.setValue(4)
                dialog.speed.setCurrentIndex(2)
                dialog.loop.setChecked(False)
                dialog._toggle_play()
                settle()
                self.assertEqual(dialog.frame.value(), 2)
                self.assertEqual(dialog.timer.interval(), 21)
                dialog._tick()
                dialog._tick()
                dialog._tick()
                settle()
                self.assertFalse(dialog.timer.isActive())
                self.assertEqual(dialog.sample_data["frame"], 4)
                dialog.loop.setChecked(True)
                dialog._toggle_play()
                settle()
                dialog._tick()
                self.assertEqual(dialog.frame.value(), 2)
                dialog._toggle_play()
                settle()
                dialog.onion.setChecked(False)
                settle()
                dialog._seek(1)
                settle()
                self.assertEqual(len(dialog.scene.items()), 1)
                dialog.range_start.setValue(0)
                dialog.range_end.setValue(23)
                dialog.speed.setCurrentIndex(1)
                # Source snapshot changes invalidate the preview cache; undo restores frame data.
                dialog.session.edit([dict(kind="insert-frame", action="action", frame=0)])
                self.assertEqual(len(dialog.session.preview_frames("action")), 25)
                dialog.session.undo()
                self.assertEqual(len(dialog.session.preview_frames("action")), 24)
                dialog._step(1)
                settle()
                self.assertEqual(dialog.sample_data["frame"], 2)
                dialog._seek(1)
                settle()
                saved = root / "saved.wc4anim.json"
                dialog.session.save_as(saved)
                self.assertEqual(client.sample(saved, "action", 0)["draws"][0]["affine"][4], 10)
                portable = root / "visual.wc4anim.zip"
                dialog.session.save_portable(portable)
                self.assertFalse(dialog.session.dirty)
                from bile_workbench.core_authoring_session import CoreAuthoringSession
                with_session = CoreAuthoringSession(client, portable)
                try:
                    self.assertEqual(with_session.sample("action", 0)["draws"][0]["affine"][4], 10)
                    self.assertFalse(with_session.dirty)
                    with self.assertRaises(CoreBridgeError):
                        with_session.save_as(root / "dangling.wc4anim.json")
                    with_session.edit([{"kind": "insert-frame", "action": "action", "frame": 1}])
                    self.assertTrue(with_session.dirty)
                    with_session.undo()
                    self.assertFalse(with_session.dirty)
                    with_session.redo()
                    with_session.save_portable(root / "edited-portable.wc4anim.zip")
                    self.assertFalse(with_session.dirty)
                finally:
                    with_session.close()
                from bile_workbench.ui_core_atlas import AtlasPicker
                picker = AtlasPicker(dialog.sample_data, "body")
                self.assertEqual(picker.entries.count(), 1)
                self.assertEqual(picker.image.pixmap().toImage().pixelColor(0, 0).red(), 255)
                picker.search.setText("absent")
                self.assertEqual(picker.entries.count(), 0)
                picker.search.setText("BODY")
                self.assertEqual(picker.entries.count(), 1)
                picker._choose()
                self.assertEqual(picker.chosen, "body")
                recovery = root / "recovery"
                recovery.mkdir()
                dialog.session.enable_recovery(recovery)
                dialog.timeline.navigate.emit(ident, 1)
                settle()
                dialog.frame_edit(True)
                settle()
                self.assertTrue(dialog.session.dirty)
                self.assertIn("Recovery 2/20", dialog.recovery_status.text())
                archives = sorted(recovery.glob("*.wc4anim.zip"))
                self.assertEqual(len(archives), 2)
                frame_counts = []
                for archive in archives:
                    recovered = CoreAuthoringSession(client, archive)
                    try:
                        frame_counts.append(recovered.project["Actions"][0]["FrameCount"])
                    finally:
                        recovered.close()
                self.assertEqual(sorted(frame_counts), [24, 25])
                dialog.session.recovery_count = 20
                self.assertIn("paused", dialog.session.checkpoint())
                self.assertEqual(len(list(recovery.glob("*.wc4anim.zip"))), 2)
                dialog.session.disable_recovery()
                dialog.session.undo()
                self.assertFalse(dialog.session.dirty)
                if dialog.session.atlas_enabled:
                    from PIL import Image
                    new_sprite = root / "green.png"
                    Image.new("RGB", (2, 2), (0, 255, 0)).save(new_sprite)
                    dialog._edit_atlas([new_sprite])
                    settle()
                    self.assertIn("green", [s["name"] for s in dialog.sample_data["sprites"]])
                    self.assertTrue(dialog.session.needs_portable_save)
                    dialog.undo()
                    settle()
                    self.assertNotIn("green", [s["name"] for s in dialog.sample_data["sprites"]])
                    self.assertFalse(dialog.session.needs_portable_save)
                    self.assertFalse(dialog.session.dirty)
                self.assertEqual(before, source.read_bytes())
            finally:
                if dialog.job is not None:
                    dialog.job.wait(130000)
                    app.processEvents()
                dialog.close()
