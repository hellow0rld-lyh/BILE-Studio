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
            with self.assertRaises(CoreBridgeError):
                client.execute("sprite-plan", project, plan)
            xml.write_text(xml.read_text() + " ")
            with self.assertRaises(CoreBridgeError):
                client.execute("sprite-validate", project)
