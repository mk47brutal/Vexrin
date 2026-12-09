# Renders the 60-second Reel: frames of ad.html through headless Chrome, encoded per scene, joined, then the audio added.
# Needs: pip install playwright numpy scipy  (and `playwright install chromium`), plus ffmpeg on PATH.
# Run audio.py first. Output goes to out/: Vexrin-Reel-with-music.mp4 and Vexrin-Reel-sound-effects-only.mp4.
import json, os, subprocess
from playwright.sync_api import sync_playwright

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, 'out')
os.makedirs(OUT, exist_ok=True)
FPS = 30
CUTS = [0, 6.5, 8.5, 13.5, 21, 32, 34.6, 42, 46, 50, 60]   # scene boundaries, all on the 120 BPM beat
ENC = ['-c:v', 'libx264', '-crf', '18', '-preset', 'veryfast', '-pix_fmt', 'yuv420p', '-r', str(FPS)]

page = os.path.join(HERE, 'page.html')
html = open(os.path.join(HERE, 'ad.html'), encoding='utf-8').read()
themes = json.load(open(os.path.join(HERE, 'themes.json')))
open(page, 'w', encoding='utf-8').write(html.replace('__THEMES__', json.dumps(themes)))

with sync_playwright() as p:
    browser = p.chromium.launch()
    pg = browser.new_page(viewport={'width': 1080, 'height': 1920})
    pg.goto('file://' + page); pg.wait_for_timeout(800)
    for k in range(len(CUTS) - 1):
        a, z = CUTS[k], CUTS[k + 1]
        name = os.path.join(OUT, f'c{k:02d}')
        ff = subprocess.Popen(['ffmpeg', '-y', '-loglevel', 'error', '-f', 'image2pipe', '-framerate', str(FPS), '-c:v', 'mjpeg',
                               '-i', '-', *ENC, name + '.part.mp4'], stdin=subprocess.PIPE)
        for w in range(max(0, round(a * FPS) - 45), round(a * FPS)): pg.evaluate(f'render({w / FPS})')  # warm the cursor spots
        for i in range(round((z - a) * FPS)):
            pg.evaluate(f'render({a + i / FPS})')
            ff.stdin.write(pg.screenshot(type='jpeg', quality=92))
        ff.stdin.close()
        if ff.wait() != 0: raise SystemExit(f'scene {k} failed')
        os.replace(name + '.part.mp4', name + '.mp4')
        print('scene', k, 'done', flush=True)
    browser.close()

with open(os.path.join(OUT, 'list.txt'), 'w') as f:
    for k in range(len(CUTS) - 1): f.write(f"file 'c{k:02d}.mp4'\n")
video = os.path.join(OUT, 'video.mp4')
subprocess.run(['ffmpeg', '-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', os.path.join(OUT, 'list.txt'), '-c', 'copy', video], check=True)
for wav, name in (('music_sfx.wav', 'Vexrin-Reel-with-music.mp4'), ('sfx.wav', 'Vexrin-Reel-sound-effects-only.mp4')):
    part = os.path.join(OUT, 'part.mp4')
    subprocess.run(['ffmpeg', '-y', '-loglevel', 'error', '-i', video, '-i', os.path.join(OUT, wav), '-map', '0:v', '-map', '1:a',
                    '-c:v', 'copy', '-c:a', 'aac', '-b:a', '192k', '-shortest', '-movflags', '+faststart', part], check=True)
    os.replace(part, os.path.join(OUT, name))
print('done:', OUT)
