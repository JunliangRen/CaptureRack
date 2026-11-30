import array
import math
import unittest

from verify_loopback import RATE, analyze_pcm, matches_output


def generate_tone(hz, level, leak_left=0, leak_right=0, dropout=False):
    pcm = array.array("h")
    for frame in range(RATE * 35 // 100):
        # Match the generator's wrapping table, with a non-aligned recording start.
        phase = (frame + 923) % (RATE // 20) * 2 * math.pi / RATE
        l, r = (gain * math.sin(frequency * phase) for gain, frequency in zip(level, hz))
        if dropout and RATE * 14 // 100 <= frame < RATE * 16 // 100:
            l = r = 0
        pcm.extend((round(l + leak_left * r), round(r + leak_right * l)))
    return analyze_pcm(pcm)


class SpeakerLoopbackTests(unittest.TestCase):
    def test_identifies_the_generator_with_table_wraps_and_silence(self):
        for hz, level in [((440, 660), (4096, 2916)), ((440, 660), (1024, 729)),
                          ((880, 1100), (5898, 4588)), ((330, 550), (7209, 5243)),
                          ((0, 0), (0, 0))]:
            with self.subTest(hz=hz, level=level):
                self.assertTrue(matches_output(generate_tone(hz, level), hz, level))

    def test_rejects_stereo_crosstalk_even_when_both_main_tones_match(self):
        hz, level = (440, 660), (4096, 2916)
        for left, right in [(0.5, 0), (0, 0.5)]:
            with self.subTest(left=left, right=right):
                sample = generate_tone(hz, level, leak_left=left, leak_right=right)
                self.assertEqual(hz, tuple(channel["hz"] for channel in sample))
                self.assertFalse(matches_output(sample, hz, level))

    def test_rejects_missing_audio_inside_an_otherwise_matching_window(self):
        hz, level = (330, 550), (7209, 5243)
        sample = generate_tone(hz, level, dropout=True)
        self.assertEqual(hz, tuple(channel["hz"] for channel in sample))
        self.assertFalse(matches_output(sample, hz, level))


if __name__ == "__main__":
    unittest.main()
