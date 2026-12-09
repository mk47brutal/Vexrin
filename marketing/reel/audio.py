# Original soundtrack and sound effects, all synthesized here (no samples, no licensed music).
# Writes music_sfx.wav (beat + effects) and sfx.wav (effects only, for pairing with a trending sound in Instagram).
import os, numpy as np, wave
HERE = os.path.dirname(os.path.abspath(__file__))

SR = 48000
DUR = 60.0
N = int(SR * DUR)
rng = np.random.default_rng(7)
BEAT = .5                       # 120 BPM
GRID0 = .5                      # beats fall on 0.5, 1.0, ... so every cut lands on a beat
DROP = 6.5                      # full beat starts with "Not anymore."

def env(n, a, d):
    t = np.arange(n) / SR
    return np.minimum(1, t / max(a, 1e-4)) * np.exp(-t / d)

def place(buf, sig, at, gain=1.0):
    i = int(at * SR)
    if i >= len(buf): return
    sig = sig[: len(buf) - i]
    buf[i:i + len(sig)] += sig * gain

from scipy.signal import lfilter
def lowpass(x, cut):
    a = np.exp(-2 * np.pi * cut / SR)
    return lfilter([1 - a], [1, -a], x)

def onepole_hp(x, cut):
    return x - lowpass(x, cut)

def kick():
    n = int(.45 * SR); t = np.arange(n) / SR
    f = 45 + 110 * np.exp(-t / .045)
    return np.sin(2 * np.pi * np.cumsum(f) / SR) * env(n, .001, .16) * 1.0

def clap():
    n = int(.25 * SR); x = rng.standard_normal(n)
    x = onepole_hp(x, 900)
    e = env(n, .001, .07)
    for k in (0.011, 0.022): e[int(k * SR):] += env(n - int(k * SR), .001, .01) * .6
    return x * e * .45

def hat(open_=False):
    n = int((.18 if open_ else .05) * SR); x = onepole_hp(rng.standard_normal(n), 6000)
    return x * env(n, .0005, .06 if open_ else .015) * .22

def note(freq, dur, kind='saw', vol=.2, a=.005, d=None):
    n = int(dur * SR); t = np.arange(n) / SR
    ph = (freq * t) % 1
    w = (2 * ph - 1) if kind == 'saw' else np.sin(2 * np.pi * freq * t) if kind == 'sine' else np.sign(np.sin(2 * np.pi * freq * t))
    e = np.minimum(1, t / a) * (np.exp(-t / d) if d else np.minimum(1, (dur - t) / .03).clip(0))
    return w * e * vol

def hz(m): return 440 * 2 ** ((m - 69) / 12)

music = np.zeros(N); sfx = np.zeros(N)

# chords: Am F C G, one per bar (2 s)
CH = [[57, 60, 64], [53, 57, 60], [48, 55, 60], [55, 59, 62]]
ROOT = [45, 41, 36, 43]
bar = 0
t = GRID0
while t < DUR - .01:
    b = int(round((t - GRID0) / BEAT))
    ci = (b // 4) % 4
    in_intro = t < DROP
    in_words = 46 <= t < 50
    # pad, a whole bar at a time
    if b % 4 == 0:
        pad = sum(note(hz(m), 2.0, 'saw', .05, a=.25) for m in CH[ci])
        pad = lowpass(pad, 900 if in_intro else 1700)
        place(music, pad, t, .6 if in_intro else .8)
    if in_intro:
        place(music, hat(), t, .5)
        if t >= 3.95: place(music, kick(), t, .35)       # heartbeat after "0 B"
    else:
        place(music, kick(), t)
        if b % 2 == 1: place(music, clap(), t)
        place(music, hat(), t + BEAT / 2)
        if b % 4 == 3: place(music, hat(True), t + BEAT / 2, .8)
        # bass: root on the beat and the off-beat, octave jump on the 4th beat
        r = ROOT[ci] + (12 if b % 4 == 3 else 0)
        bs = lowpass(note(hz(r), .22, 'saw', .35, d=.12), 500)
        place(music, bs, t); place(music, bs, t + BEAT / 2, .7)
        # small pluck melody on top
        mel = [76, 72, 74, 71][ci] if b % 2 == 0 else [72, 69, 67, 74][ci]
        if 8.5 <= t < 42 or t >= 50:
            place(music, note(hz(mel), .3, 'square', .045, d=.09), t + (BEAT / 2 if b % 4 == 1 else 0))
        if in_words:                                     # build: 16th hats
            for k in range(4): place(music, hat(), t + k * BEAT / 4, .7)
    t += BEAT
# riser into the drop and a crash on it
n = int(1.2 * SR); x = onepole_hp(rng.standard_normal(n), 2000) * np.linspace(0, 1, n) ** 2 * .25
place(music, x, DROP - 1.2)
crash = onepole_hp(rng.standard_normal(int(1.4 * SR)), 4000) * env(int(1.4 * SR), .001, .45) * .25
for at in (DROP, 50.0): place(music, crash, at)
# end: last hit and let it ring
music[int(59.0 * SR):] *= np.linspace(1, 0, N - int(59.0 * SR))

# ---------- effects ----------
def click():
    n = int(.03 * SR); return onepole_hp(rng.standard_normal(n), 3000) * env(n, .0003, .004) * .9 + note(1800, .03, 'sine', .3, a=.0005, d=.004)
def pop():
    n = int(.12 * SR); t = np.arange(n) / SR
    return np.sin(2 * np.pi * np.cumsum(500 + 900 * (1 - np.exp(-t / .02))) / SR) * env(n, .001, .04) * .5
def whoosh(d=.45):
    n = int(d * SR); x = rng.standard_normal(n); e = np.sin(np.linspace(0, np.pi, n)) ** 2
    lo = lowpass(x, 1200); return (x - lo * .3) * e * .12 + lo * e * .25
def buzz():
    return lowpass(note(110, .45, 'square', .25, a=.002), 1600) + lowpass(note(116, .45, 'square', .2, a=.002), 1600)
def ding(base=880):
    return note(base, .9, 'sine', .28, a=.002, d=.25) + note(base * 1.5, .9, 'sine', .16, a=.002, d=.2) + note(base * 2, .9, 'sine', .07, a=.002, d=.12)
def key():
    n = int(.05 * SR); return lowpass(rng.standard_normal(n), 2500) * env(n, .0005, .012) * .8
def tick():
    return note(2400, .03, 'sine', .25, a=.0005, d=.008)
def down():
    n = int(.4 * SR); t = np.arange(n) / SR
    return np.sin(2 * np.pi * np.cumsum(700 * np.exp(-t / .2) + 200) / SR) * env(n, .002, .15) * .3
def up():
    return down()[::-1] * .9

for at in (3.75, 11.0, 12.6, 21.65, 23.0, 24.8, 26.35, 33.85, 35.65, 37.0, 37.85): place(sfx, click(), at)
place(sfx, click(), 12.05, .5)                       # drop the dragged button
for at in (9.45, 32.75): place(sfx, pop(), at)
for at in (23.3, 34.6): place(sfx, pop(), at, .6)    # dialogs open
place(sfx, buzz(), 1.8)
for at in (6.15, 13.45, 31.85, 34.45, 41.85, 45.85, 49.85): place(sfx, whoosh(), at)
for at in (21.95, 22.05, 22.2): place(sfx, key(), at)
for at, f in ((12.95, 1046), (19.2, 880), (34.15, 1046), (41.0, 880), (31.0, 988)): place(sfx, ding(f), at, .8)
place(sfx, down(), 16.0); place(sfx, up(), 17.8)
for k in range(8): place(sfx, tick(), 42 + k * .5)

def write(name, x):
    x = x / (np.max(np.abs(x)) + 1e-9)
    x = np.tanh(2.2 * x) / np.tanh(2.2) * .89   # gentle limiting so it is loud enough on a phone
    st = np.stack([x, x], 1)
    with wave.open(name, 'wb') as w:
        w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR)
        w.writeframes((st * 32767).astype(np.int16).tobytes())

write((os.makedirs(os.path.join(HERE, 'out'), exist_ok=True) or os.path.join(HERE, 'out', 'music_sfx.wav')), music * .75 + sfx * 1.0)
write(os.path.join(HERE, 'out', 'sfx.wav'), sfx)
print('audio done')
