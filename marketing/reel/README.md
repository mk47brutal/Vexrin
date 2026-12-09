# Vexrin demo Reel

The 60-second vertical video (1080x1920, 30 fps) used for Instagram Reels and on the website.

- `ad.html`: every scene, drawn by `render(t)` for any time `t` in seconds. The Vexrin window, dialogs and page button
  are drawn from the real app's layout, wording and theme colors (`themes.json`, from `scripts/generate-themes.py`).
- `audio.py`: the soundtrack (an original 120 BPM beat) and sound effects, all synthesized, no samples.
- `render.py`: renders the frames with headless Chrome and builds two files in `out/`: one with the beat, and one with
  sound effects only, for pairing with a sound picked in Instagram.

```
pip install playwright numpy scipy
playwright install chromium
python audio.py
python render.py
```

The download speeds and times shown in the video are illustrative.
