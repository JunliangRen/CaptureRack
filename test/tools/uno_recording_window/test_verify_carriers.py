import math
import unittest

from verify import check_carrier


class CarrierTests(unittest.TestCase):
    def test_wrapped_carriers_with_a_quiet_interval_and_gate_transients(self):
        for hz in (330, 440, 550, 660, 880, 1100):
            with self.subTest(hz=hz):
                table = [round(4000 * math.sin(2 * math.pi * hz * i / 48000)) for i in range(2400)]
                samples = [0] * 4791 + [-1, 1] * 8 + table * 4
                self.assertEqual(hz, check_carrier(samples, hz))

    def test_silence_and_a_swapped_channel_are_rejected(self):
        for samples in ([0] * 4800, [math.sin(2 * math.pi * 440 * i / 48000) for i in range(4800)]):
            with self.assertRaises(AssertionError):
                check_carrier(samples, 550)
