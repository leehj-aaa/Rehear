"""Draft yawn sounds built only from breath clips already in the project (no voice): a slowed inhale, a held
moment, then the existing sigh as the exhale. Timed to each ACT_12 yawn clip. Written next to the review renders."""
import wave, math, os, array
A = r"D:\Github\ReHear\Assets\Resources\Study\Audio"
OUT = r"D:\Github\ReHear\_Blender\Review\ACT_12_yawn\audio"
os.makedirs(OUT, exist_ok=True)
SR = 44100
def load(name):
    w = wave.open(os.path.join(A, name), 'rb'); sr = w.getframerate(); d = w.readframes(w.getnframes()); w.close()
    a = array.array('h'); a.frombytes(d); x = [v / 32768.0 for v in a]
    return resample(x, SR / sr)
def resample(x, ratio):                         # ratio > 1: longer (and lower when played at the same rate)
    n = int(len(x) * ratio); out = [0.0] * n
    for i in range(n):
        p = i / ratio; j = int(p); f = p - j
        out[i] = x[j] * (1 - f) + (x[j + 1] if j + 1 < len(x) else 0.0) * f
    return out
def trim(x, thr=0.004):
    i = next((k for k, v in enumerate(x) if abs(v) > thr), 0); j = len(x) - next((k for k, v in enumerate(reversed(x)) if abs(v) > thr), 0)
    return x[max(0, i - 400): j + 400]
def fade(x, a, r):
    n = len(x); a = int(a * SR); r = int(r * SR)
    return [v * min(1.0, k / a if a else 1.0, (n - k) / r if r else 1.0) for k, v in enumerate(x)]
def norm(x, peak_db):
    m = max(abs(v) for v in x) or 1.0; g = 10 ** (peak_db / 20) / m
    return [v * g for v in x]
def swell(x, start=0.35):                       # an inhale grows towards its end
    n = len(x); return [v * (start + (1 - start) * (k / n) ** 1.5) for k, v in enumerate(x)]
def save(name, x):
    w = wave.open(os.path.join(OUT, name), 'wb'); w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR)
    w.writeframes(array.array('h', [int(max(-1, min(1, v)) * 32767) for v in x]).tobytes()); w.close()
    rms = math.sqrt(sum(v * v for v in x) / len(x)); print("[AUDIO] %-26s %.2fs peak %.1f dBFS rms %.1f dBFS" % (name, len(x) / SR, 20 * math.log10(max(abs(v) for v in x)), 20 * math.log10(rms)))
breath = trim(load("DrowsyBreath.wav")); sigh = {"F": trim(load("BoredSighFemale.wav")), "M": trim(load("BoredSighMale.wav"))}
# clip: (gender, onset, attack, hold) in frames at 30 fps, pitch (1 = as recorded, higher = lower voice), exhale level
CLIPS = {"ACT_12_Yawn_01_F": ("F", 8, 30, 20, 1.00, -14), "ACT_12_Yawn_01_M": ("M", 12, 36, 26, 1.22, -12),
         "ACT_12_Yawn_02_F": ("F", 6, 28, 16, 0.94, -12), "ACT_12_Yawn_02_M": ("M", 10, 32, 30, 1.30, -18)}
for name, (g, on, att, hold, pitch, ex_db) in CLIPS.items():
    inhale_len = att / 30.0
    inh = resample(breath, pitch); inh = resample(inh, inhale_len * SR / len(inh)) if abs(len(inh) / SR - inhale_len) > 0.05 else inh
    inh = norm(fade(swell(inh), 0.18, 0.10), -20 if name.endswith("02_M") else -17)
    ex = norm(fade(resample(sigh[g], pitch), 0.05, 0.35), ex_db)
    gap = [0.0] * int(hold / 30.0 * 0.55 * SR)
    save(name + ".wav", [0.0] * int(0.02 * SR) + inh + gap + ex)
    print("[AUDIO]   starts with the clip at frame %d; the exhale begins %.2f s after the sound starts" % (on, 0.02 + len(inh) / SR + len(gap) / SR))
