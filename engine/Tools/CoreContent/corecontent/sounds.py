import math, wave
import numpy as np

RATE = 44100


def tone(freq, seconds, shape="sine", decay=8.0, volume=0.5):
    t = np.arange(int(RATE * seconds)) / RATE
    phase = 2 * math.pi * freq * t
    if shape == "sine":
        w = np.sin(phase)
    else:
        w = np.tanh(4 * np.sin(phase)) * 0.6
    env = np.exp(-decay * t) * np.clip(t / 0.004, 0, 1)  # 4 ms attack avoids a click
    return w * env * volume


def sequence(notes):
    return np.concatenate([tone(*n) for n in notes])


def write(path, samples):
    # Fade the last 8 ms to silence: a tone cut off mid-swing ends with a click.
    samples = samples.copy()
    fade = min(len(samples), int(RATE * 0.008))
    samples[len(samples) - fade:] *= np.linspace(1, 0, fade)
    pcm = (np.clip(samples, -1, 1) * 32767).astype("<i2")
    with wave.open(path, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(RATE)
        w.writeframes(pcm.tobytes())


# The editor plays its feedback blips straight to the device at the file's own level, outside the mixer: at a game sound's level they were three times too loud.
EDITOR_LEVEL = 1 / 3


def success():
    return sequence([(659.25, 0.09, "sine", 18), (987.77, 0.22, "sine", 10)]) * EDITOR_LEVEL


def fail():
    return sequence([(311.13, 0.11, "square", 14, 0.4), (207.65, 0.26, "square", 9, 0.4)]) * EDITOR_LEVEL


def exported():
    return sequence([(523.25, 0.08, "sine", 16), (659.25, 0.08, "sine", 16), (783.99, 0.08, "sine", 16), (1046.5, 0.35, "sine", 7)]) * EDITOR_LEVEL
