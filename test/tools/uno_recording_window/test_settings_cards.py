import copy
import hashlib
import importlib.util
import json
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[3]
SOURCE = ROOT / "third_party/communitytoolkit-settings"
COMPARISON = ROOT / "test/tools/winui_studio_window/compare_hosts.py"
spec = importlib.util.spec_from_file_location("compare_hosts", COMPARISON)
hosts = importlib.util.module_from_spec(spec)
spec.loader.exec_module(hosts)


class SettingsCardTests(unittest.TestCase):
    def test_uno_builds_the_native_package_sources(self):
        upstream = json.loads((SOURCE / "upstream.json").read_text())
        native = ET.parse(ROOT / "src/UI/CaptureRack.App/CaptureRack.App.csproj")
        package = native.find(".//PackageReference[@Include='CommunityToolkit.WinUI.Controls.SettingsControls']")
        self.assertEqual(package.get("Version"), upstream["packageVersion"])
        self.assertEqual({p.name for p in SOURCE.iterdir() if p.name != "upstream.json"},
                         {Path(path).name for path in upstream["blobs"]})
        for path, expected in upstream["blobs"].items():
            with self.subTest(path=path):
                data = (SOURCE / Path(path).name).read_bytes().replace(b"\r\n", b"\n")
                blob = f"blob {len(data)}\0".encode() + data
                self.assertEqual(hashlib.sha1(blob).hexdigest(), expected)

    def setUp(self):
        row = dict(name="ThemePicker", X=628, Y=123, width=170, height=32,
                   automationName="Theme", IsTabStop=True, tags=["Dark", "System", "Light"])
        self.native = dict(backVisible=True, focused="BackButton", noticeTitle=None, scale=1.5, ActualWidth=900, ActualHeight=600,
                           rows=[row, dict(row, name="AudioOutputPicker", X=608, Y=405, width=190,
                                           tags=[], automationName="Monitor output")])
        self.uno = copy.deepcopy(self.native)

    def test_device_name_may_widen_the_editor_while_keeping_its_edge(self):
        self.uno["rows"][1].update(X=588, width=210, Y=410)
        hosts.compare(self.native, self.uno)

    def test_empty_endpoint_list_does_not_insert_an_extra_settings_banner(self):
        self.uno["noticeTitle"] = "No audio outputs found."
        with self.assertRaises(AssertionError):
            hosts.compare(self.native, self.uno)

    def test_matching_viewports_use_the_same_display_scale(self):
        self.uno["scale"] = 2
        with self.assertRaises(AssertionError):
            hosts.compare(self.native, self.uno)

    def test_long_translated_menu_allows_font_metrics_with_a_fixed_trailing_edge(self):
        for state in self.native, self.uno:
            state["rows"].append(dict(state["rows"][0], name="SettingsDeinterlacePicker", X=536, Y=497, width=263))
        self.uno["rows"][-1].update(X=529, width=270)
        hosts.compare(self.native, self.uno)
        self.uno["rows"][-1].update(X=510, width=289)
        with self.assertRaises(AssertionError):
            hosts.compare(self.native, self.uno)

    def test_layout_focus_and_accessibility_regressions_are_detected(self):
        for changes in [dict(X=568), dict(Y=103), dict(automationName=""), dict(IsTabStop=False), dict(tags=["Light"])]:
            with self.subTest(changes=changes):
                candidate = copy.deepcopy(self.native)
                candidate["rows"][0].update(changes)
                with self.assertRaises(AssertionError):
                    hosts.compare(self.native, candidate)
