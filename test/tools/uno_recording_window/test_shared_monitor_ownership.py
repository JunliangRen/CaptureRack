"""The WinUI reference and the two Uno workspaces must compile the same monitor tree."""
import unittest
from pathlib import Path
from xml.etree import ElementTree as ET

UI = Path(__file__).resolve().parents[3] / "src" / "UI"
STUDIO = "{using:CaptureRack.Studio}"
HOSTS = ("CaptureRack.App/MainWindow.xaml", "CaptureRack.Uno/MonitorWorkspace.xaml", "CaptureRack.Uno/RfFileWorkspace.xaml")


class SharedMonitorOwnership(unittest.TestCase):
    def test_framework_projects_import_the_same_xaml_and_code(self):
        for host in ("CaptureRack.App", "CaptureRack.Uno"):
            project = ET.parse(UI / host / (host + ".csproj"))
            self.assertIn("../CaptureRack.Studio/Studio.projitems", [item.get("Project") for item in project.iter("Import")])
        shared = ET.parse(UI / "CaptureRack.Studio/Studio.projitems")
        self.assertTrue(any(item.get("Include", "").endswith("*.xaml") for item in shared.iter("Page")))
        self.assertTrue(any(item.get("Include", "").endswith("*.xaml.cs") for item in shared.iter("Compile")))

    def test_settings_meter_and_monitor_events_have_one_owner(self):
        studio = UI / "CaptureRack.Studio"
        bindings = (studio / "StudioMonitorBindings.cs").read_text(encoding="utf8")
        for name in ("CaptureRack.App", "CaptureRack.Uno"):
            host = "\n".join(p.read_text(encoding="utf8") for p in (UI / name).glob("*.cs"))
            self.assertEqual(1, host.count("new Studio.StudioMonitorBindings"), name)
            for event in ("AudioOutputsRequested", "AudioOutputChanged", "PreviewDeinterlaceChanged",
                          "PreviewAspectChanged", "PreviewMatrixChanged", "AudioMonitorToggled",
                          "AudioMonitorRouteChanged", "AudioMonitorVolumeChanged", "MonitorRouteSelected"):
                self.assertIn(f".{event} +=", bindings)
                self.assertNotIn(f".{event} +=", host)
        for view in ("Controls/PreviewMonitorOptionsBar.xaml.cs", "SettingsView.xaml.cs"):
            code = (studio / view).read_text(encoding="utf8")
            self.assertIn("StudioMonitorPickers.ApplyDisplay(", code)
            self.assertIn("StudioMonitorPickers.ShowOutputs(", code)

    def test_rf_transport_wires_buttons_in_studio_only(self):
        studio = UI / "CaptureRack.Studio"
        for control, buttons in (
            ("StudioRfPlaybackBar", ("RfPlayPauseButton", "RfStepBack", "RfStepForward")),
            ("StudioFullscreenCommands", ("PlaybackButton", "StepBackButton", "StepForwardButton")),
        ):
            code = (studio / (control + ".xaml.cs")).read_text(encoding="utf-8-sig")
            self.assertIn("BindButtons(" + ", ".join(buttons) + ")", code)
            tree = ET.parse(studio / (control + ".xaml"))
            for name in buttons:
                button = next(node for node in tree.iter()
                              if node.get("{http://schemas.microsoft.com/winfx/2006/xaml}Name") == name)
                self.assertIsNone(button.get("Click"))
                self.assertIsNone(button.get("Tag"))
        for host in ("CaptureRack.App/MainWindow.xaml.cs", "CaptureRack.Uno/RfFileWorkspace.xaml.cs",
                     "CaptureRack.Studio/FullscreenPreviewWindow.xaml.cs"):
            code = (UI / host).read_text(encoding="utf-8-sig")
            self.assertNotRegex(code, r"(?:RfStepBack|RfStepForward|RfPlayPauseButton|PreviousField|NextField|PlayButton|"
                                      r"StepBackButton|StepForwardButton|PlaybackButton)\.Click\s*\+=")

    def test_picture_composition_has_one_owner(self):
        stage = ET.parse(UI / "CaptureRack.Studio/StudioMonitorStage.xaml")
        self.assertEqual(len(list(stage.iter(STUDIO + "StudioMonitorPicture"))), 1)
        picture = ET.parse(UI / "CaptureRack.Studio/StudioMonitorPicture.xaml")
        layers = ["StudioPreviewPicture", "StudioPreviewHud", "StudioPreviewPlaceholder", "StudioRecordingTally"]
        for name in layers:
            self.assertEqual(len(list(picture.iter(STUDIO + name))), 1, name)
        for host in HOSTS:
            tree = ET.parse(UI / host)
            self.assertEqual(len(list(tree.iter(STUDIO + "StudioCapturePage"))), 1, host)
            self.assertFalse(list(tree.iter(STUDIO + "StudioMonitorStage")), host)
            for name in layers:
                self.assertFalse(any(True for _ in tree.iter(STUDIO + name)), (host, name))

    def test_detached_and_embedded_pictures_use_the_same_placeholder(self):
        for window in ("StudioMonitorPicture.xaml", "FullscreenPreviewWindow.xaml"):
            tree = ET.parse(UI / "CaptureRack.Studio" / window)
            self.assertEqual(len(list(tree.iter(STUDIO + "StudioPreviewPlaceholder"))), 1, window)

    def test_capture_page_owns_workbench_inspector_and_footer(self):
        page = ET.parse(UI / "CaptureRack.Studio/StudioCapturePage.xaml")
        controls = ("StudioCaptureWorkbench", "StudioWorkspaceStage", "StudioTransportFooter", "StudioFooterGrid",
                    "StudioCaptureCommands", "StudioRecordingClock", "StudioRfMeasurements", "StudioTelemetryStrip", "StudioStatusFooter")
        for name in controls:
            self.assertEqual(len(list(page.iter(STUDIO + name))), 1, name)
            for host in HOSTS:
                self.assertFalse(list(ET.parse(UI / host).iter(STUDIO + name)), (host, name))
        self.assertEqual([r.get("Height") for r in page.getroot()[0]], ["*", "Auto"])
        self.assertEqual(page.find(".//" + STUDIO + "StudioTransportFooter").get("Grid.Row"), "1")
        for host in HOSTS:
            self.assertIsNotNone(ET.parse(UI / host).find(".//" + STUDIO + "StudioCapturePage.Inspector"))

    def test_native_and_uno_share_the_audio_meter_column(self):
        control = "{using:CaptureRack.App.Controls}BroadcastMeterControl"
        page = ET.parse(UI / "CaptureRack.Studio/StudioCapturePage.xaml")
        slot = page.find(".//" + STUDIO + "StudioWorkspaceStage.OuterMeter")
        self.assertEqual([child.tag for child in slot], [control])
        for host in HOSTS:
            self.assertFalse(list(ET.parse(UI / host).iter(control)), host)

    def test_pause_and_step_use_the_shared_inspection_worker(self):
        for source in ("CaptureRack.App/MainWindow.Rf.cs", "CaptureRack.Uno/RfFileWorkspace.Inspection.cs"):
            code = (UI / source).read_text(encoding="utf-8")
            self.assertIn(".ResolveAsync(", code, source)
            self.assertIn(".RenderAsync(", code, source)
            for duplicate in ("new RfFieldRenderer(", "RfFieldInspection.Locate(", ".WithinPair(", ".RenderInspection("):
                self.assertNotIn(duplicate, code, source)

    def test_decoder_controls_and_events_have_one_owner(self):
        tree = ET.parse(UI / "CaptureRack.Studio/StudioRfDecoderToolbar.xaml")
        for name in ("StudioRfSelectors", "StudioRfOptionsButton", "StudioRfDecoderMenu"):
            self.assertEqual(len(list(tree.iter(STUDIO + name))), 1, name)
        self.assertEqual(len(list(ET.parse(UI / HOSTS[2]).iter(STUDIO + "StudioRfDecoderToolbar"))), 1)
        inspector = (UI / "CaptureRack.App/Views/RfInspectorView.xaml.cs").read_text(encoding="utf8")
        self.assertIn("Studio.StudioRfDecoderToolbar PreviewOptions", inspector)

    def test_instrument_composition_has_one_owner(self):
        deck = ET.parse(UI / "CaptureRack.Studio/StudioInstrumentDeck.xaml")
        parts = ("StudioWaveformCard", "StudioVectorscope", "StudioSpectrumBody", "StudioEventList", "StudioEventFilters", "StudioSplitInstrumentPicker", "StudioRfScopeCard")
        for part in parts:
            self.assertEqual(len(list(deck.iter(STUDIO + part))), 1, part)
        stage = ET.parse(UI / "CaptureRack.Studio/StudioWorkspaceStage.xaml")
        slot = stage.find(".//" + STUDIO + "StudioMonitorStage.Instruments")
        self.assertEqual([child.tag for child in slot], [STUDIO + "StudioInstrumentDeck"])
        self.assertEqual(len(list(stage.iter(STUDIO + "StudioStageToolbar"))), 1)
        for host in HOSTS:
            tree = ET.parse(UI / host)
            self.assertFalse(list(tree.iter(STUDIO + "StudioStageToolbar")), host)
            self.assertFalse(list(tree.iter(STUDIO + "StudioInstrumentDeck")), host)
            workspace = tree.find(".//" + STUDIO + "StudioCapturePage")
            self.assertEqual(workspace.get("HasPlaybackRow") == "True", host != HOSTS[1], host)
            self.assertFalse(list(tree.iter(STUDIO + "StudioRfPlaybackBar")), host)
            for part in parts[:-1]:
                self.assertEqual(len(list(tree.iter(STUDIO + part))), 0, (host, part))
        rf = ET.parse(UI / HOSTS[2])
        self.assertIsNone(rf.find(".//" + STUDIO + "StudioRfScopeCard"))
        self.assertFalse(any(element.tag.endswith("Polyline") for element in rf.iter()))

    def test_only_the_output_card_binds_destination_text_and_editability(self):
        for directory, files in (("CaptureRack.App", ["MainWindow.Settings.cs", "MainWindow.xaml.cs"]),
                                 ("CaptureRack.Uno", ["MonitorWorkspace.Encoding.cs", "MonitorWorkspace.xaml.cs"]),
                                 ("CaptureRack.Uno", ["RfFileWorkspace.xaml.cs", "RfFileWorkspace.Receiver.cs"])):
            code = "".join((UI / directory / path).read_text(encoding="utf8") for path in files)
            self.assertEqual(code.count(".ApplyDestinationLanguage("), 1)
            self.assertEqual(code.count(".SetDestinationEditable("), 1)
            for control in ("OutputHeading.Text", "RecordingLabelBox.IsEnabled", "RecordingLabelBox.PlaceholderText"):
                self.assertNotIn(control, code)

    def test_output_cards_use_the_shared_recording_volume(self):
        for path in ("CaptureRack.App/MainWindow.Settings.cs", "CaptureRack.Uno/MonitorWorkspace.Encoding.cs",
                     "CaptureRack.Uno/RfFileWorkspace.Receiver.cs"):
            code = (UI / path).read_text(encoding="utf8")
            self.assertIn("RecordingStorageMonitor", code)
            self.assertNotIn("RecordingFolderProbe<", code)
            self.assertIn(".ShowStorage(", code)
        card = (UI / "CaptureRack.Studio/StudioOutputCard.xaml.cs").read_text(encoding="utf8")
        self.assertIn("reading.Display(", card)

    def test_studio_shortcuts_use_shared_dispatch_on_both_hosts(self):
        for host in ("CaptureRack.App/MainWindow.xaml.cs", "CaptureRack.Uno/MainPage.Shortcuts.cs"):
            code = (UI / host).read_text(encoding="utf8")
            self.assertIn("StudioWindowCommands windowCommands", code)
            self.assertIn("windowCommands.TryInvoke(command,", code)
            self.assertNotIn("StudioShortcut.Escape", code)
            self.assertNotIn("StudioShortcut.Inspector", code)
            self.assertNotIn("StudioShortcutPolicy.AllowsLayout", code)
            self.assertNotIn("case StudioShortcut.Mute", code)

        router = (UI.parent / "Processing/CaptureRack.Monitoring/Session/StudioWindowCommands.cs").read_text(encoding="utf8")
        self.assertIn("StudioWorkspaceShortcuts Workspace", router)
        self.assertIn("Workspace.TryInvoke(command,", router)

    def test_inspector_gestures_have_one_owner_across_all_capture_pages(self):
        header = (UI / "CaptureRack.Studio/StudioHeader.xaml.cs").read_text(encoding="utf8")
        for host in ("CaptureRack.App", "CaptureRack.Uno"):
            source = "\n".join(p.read_text(encoding="utf8") for p in (UI / host).glob("*.cs"))
            self.assertEqual(1, source.count(".BindInspector(windowCommands,"), host)
            for binding in ("OpenInspectorFromFooterRequested", "ToggleInspectorButton.Click", "PinInspectorButton.Click",
                            "CloseInspectorButton.Click", "InspectorScrim.Tapped"):
                self.assertEqual(1, header.count(binding + " +="), binding)
                self.assertNotIn(binding + " +=", source, host)

    def test_capture_buttons_and_shortcuts_dispatch_in_the_shared_controls(self):
        control = (UI / "CaptureRack.Studio/StudioCaptureCommands.xaml.cs").read_text(encoding="utf8")
        for name in ("StartButton", "RecordButton"):
            self.assertIn(name + ".Click +=", control)
        for host in HOSTS:
            code = (UI / (host + ".cs")).read_text(encoding="utf8")
            self.assertIn("CapturePage.TryInvokeTransport(command)", code, host)
            self.assertNotRegex(code, r"(?<!Placeholder)(?:StartButton|PreviewButton|RecordButton)(?:Part)?\.Click\s*\+=", host)
            self.assertIn(".PreviewRequested +=", code, host)
            self.assertIn(".RecordRequested +=", code, host)

    def test_rf_slider_input_is_owned_by_the_shared_timeline(self):
        timeline = (UI / "CaptureRack.Studio/StudioRfTimeline.xaml.cs").read_text(encoding="utf8")
        self.assertEqual(timeline.count("RfSeek.ValueChanged +="), 1)
        for path in ("CaptureRack.App/MainWindow.xaml.cs", "CaptureRack.App/MainWindow.Rf.cs",
                     "CaptureRack.Uno/RfFileWorkspace.xaml.cs"):
            host = (UI / path).read_text(encoding="utf8")
            self.assertNotRegex(host, r"(?:RfSeek|Progress|Timeline\.Seek)\.ValueChanged\s*\+=", path)
            self.assertNotIn(".SampleAt(args.NewValue)", host, path)

    def test_rf_controls_have_one_markup_owner(self):
        stage = ET.parse(UI / "CaptureRack.Studio/StudioWorkspaceStage.xaml")
        self.assertEqual(len(list(stage.iter(STUDIO + "StudioRfPlaybackBar"))), 1)
        bar = ET.parse(UI / "CaptureRack.Studio/StudioRfPlaybackBar.xaml")
        self.assertEqual(len(list(bar.iter(STUDIO + "StudioRfTimeline"))), 1)
        owners = {

            "StudioRfInspector": ("CaptureRack.App/Views/RfInspectorView.xaml", HOSTS[2],
                                  ("StudioRfSourceCard", "StudioRfTuning", "StudioRfTelemetry")),
        }
        for control, (native, uno, children) in owners.items():
            shared = ET.parse(UI / "CaptureRack.Studio" / (control + ".xaml"))
            for child in children:
                self.assertEqual(len(list(shared.iter(STUDIO + child))), 1, child)
            for host in (native, uno):
                tree = ET.parse(UI / host)
                self.assertEqual(len(list(tree.iter(STUDIO + control))), 1, host)
                for child in children:
                    self.assertEqual(len(list(tree.iter(STUDIO + child))), 0, (host, child))

    def test_fullscreen_hosts_use_the_same_bar(self):
        paths = ("CaptureRack.Studio/FullscreenPreviewWindow.xaml", *HOSTS[1:])
        for host in paths:
            tree = ET.parse(UI / host)
            self.assertEqual(len(list(tree.iter(STUDIO + "StudioFullscreenBar"))), 1, host)
            self.assertFalse(any(True for _ in tree.iter(STUDIO + "StudioFullscreenCommands")), host)
        bar = ET.parse(UI / "CaptureRack.Studio/StudioFullscreenBar.xaml")
        self.assertEqual(len(list(bar.iter(STUDIO + "StudioFullscreenCommands"))), 1)


    def test_source_information_pages_are_shared(self):
        for name in ("PlannedBackendStageView", "PlannedBackendInspectorView"):
            self.assertTrue((UI / "CaptureRack.Studio" / "Controls" / (name + ".xaml")).is_file())
            self.assertFalse((UI / "CaptureRack.App" / "Views" / (name + ".xaml")).exists())
            self.assertIsNotNone(ET.parse(UI / "CaptureRack.Uno/MainPage.xaml").find(".//{using:CaptureRack.App.Views}" + name))
