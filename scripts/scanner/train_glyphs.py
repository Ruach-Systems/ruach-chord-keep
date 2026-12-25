"""Optional, offline build of the chord alphabet supplement and writer tests.
Use the UJI Pen Characters v2 ZIP as downloaded. See docs/handwriting.md.
The shipped app requires neither Python nor the training set.
"""
from collections import defaultdict
from pathlib import Path
from zipfile import ZipFile
import hashlib
import random
import sys

import numpy as np
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
MODEL = ROOT / 'src/ChordLibrary.Scanner/Model'
FIXTURES = ROOT / 'tests/ChordLibrary.Native.Tests/Handwriting'
LABELS = "ABCDEFGbm23456790()#|/[]+"
# UJI has no sharps, bars, slashes, square brackets or plus signs.
MARKS = {
    '#': [[(38, 0), (22, 100)], [(79, 0), (63, 100)],
          [(0, 39), (100, 28)], [(0, 72), (100, 61)]],
    '|': [[(0, 0), (0, 100)]], '/': [[(55, 0), (0, 100)]],
    '[': [[(34, 0), (0, 0), (0, 100), (34, 100)]],
    ']': [[(0, 0), (34, 0), (34, 100), (0, 100)]],
    '+': [[(50, 0), (50, 100)], [(0, 50), (100, 50)]],
}


def samples(archive):
    assert hashlib.sha256(archive.read_bytes()).hexdigest() == '0881b522911b99d9922820289441b50fd3d307f71cd7f9cc70e86872424a5f90'
    data = defaultdict(lambda: defaultdict(list))
    with ZipFile(archive) as z:
        lines = iter(z.read('ujipenchars2.txt').decode('utf8').splitlines())
        for line in lines:
            if not line.startswith('WORD '):
                continue
            _, label, key = line.split()
            strokes = []
            for _ in range(int(next(lines).split()[1])):
                numbers = list(map(int, next(lines).split('#')[1].split()))
                strokes.append(list(zip(numbers[::2], numbers[1::2])))
            data[key.split('-')[0]][label].append(strokes)
    assert len(data) == 60
    return data


def glyph(strokes, size, width, slant, stretch, jitter):
    pts = [p for stroke in strokes for p in stroke]
    xs, ys = zip(*pts)
    scale = size / max((max(xs) - min(xs)) * stretch, max(ys) - min(ys), 1)
    paths = []
    for stroke in strokes:
        path = []
        for x, y in stroke:
            y = (y - min(ys)) * scale
            x = (x - min(xs)) * scale * stretch - y * slant
            path.append((round(x + size + random.uniform(-jitter, jitter)),
                         round(y + size + random.uniform(-jitter, jitter))))
        paths.append(path)
    ink = Image.new('L', (size * 3, size * 3))
    draw = ImageDraw.Draw(ink)
    for path in paths:
        draw.line(path, fill=255, width=width, joint='curve')
        for x, y in (path[0], path[-1]):
            r = width // 2
            draw.ellipse((x-r, y-r, x+r, y+r), fill=255)
    return ink.crop(ink.getbbox())


def fixtures(data):
    random.seed(912)
    FIXTURES.mkdir(parents=True, exist_ok=True)
    for name, entries in data.items():
        if not name.startswith('tst'):
            continue
        img = Image.new('L', (1300, 420), 250)
        width = random.randint(4, 7)
        slant = random.uniform(-.05, .12)
        for row, text in enumerate(['A   B   C   D   E   F   G', 'Bb   F#   D/F#   Am', '[C]   (G)   |   -   .']):
            x = 44
            for char in text:
                if char == ' ':
                    x += 32
                    continue
                y = 38 + row * 132 + random.randint(-3, 3)
                if char in '.-':
                    w = 7 if char == '.' else 36
                    y += 55 if char == '.' else 31
                    ImageDraw.Draw(img).line((x, y, x+w, y), 31, width)
                    x += w + 9
                    continue
                strokes = MARKS[char] if char in MARKS else random.choice(entries[char])
                ink = glyph(strokes, 61 if char != 'm' else 47, width, slant, 1, .3)
                img.paste(29, (x, y+68-ink.height, x+ink.width, y+68), ink)
                x += ink.width + 9
        img.convert('1', dither=Image.Dither.NONE).save(FIXTURES / (name + '.png'))


def train(data):
    import torch
    from torch import nn
    random.seed(515)
    torch.manual_seed(515)
    torch.set_num_threads(4)
    train_set = [w for name, w in data.items() if name.startswith('trn')]
    assert len(train_set) == 40
    images, targets = [], []
    for idx, label in enumerate(LABELS):
        for i in range(960):
            strokes = MARKS.get(label) or train_set[i % 40][label][i // 40 % 2]
            size = 60
            jitter = random.uniform(0, 3 if label in MARKS else .8)
            slant = .08 if label in '|/' else .18
            ink = glyph(strokes, size, random.randint(3, 10),
                        random.uniform(-slant, slant), random.uniform(.78, 1.24), jitter)
            scale = random.uniform(24.5, 27.5) / max(ink.size)
            ink = ink.resize(tuple(max(1,round(n*scale)) for n in ink.size), Image.Resampling.BILINEAR)
            img = Image.new('L', (32,32))
            img.paste(ink, ((32-ink.width)//2, (32-ink.height)//2))
            images.append(np.asarray(img))
            targets.append(idx)
    x = torch.from_numpy(np.stack(images)).float().unsqueeze(1) / 255
    y = torch.tensor(targets)
    net = nn.Sequential(nn.Conv2d(1, 12, 3, padding=1), nn.ReLU(), nn.MaxPool2d(2),
                        nn.Conv2d(12, 24, 3, padding=1), nn.ReLU(), nn.MaxPool2d(2),
                        nn.Conv2d(24, 40, 3, padding=1), nn.ReLU(), nn.MaxPool2d(2),
                        nn.Flatten(), nn.Linear(640, 96), nn.ReLU(), nn.Dropout(.2),
                        nn.Linear(96, len(LABELS)))
    opt = torch.optim.AdamW(net.parameters(), lr=.002)
    for epoch in range(12):
        correct = 0
        for ids in torch.randperm(len(x)).split(128):
            scores = net(x[ids])
            loss = nn.functional.cross_entropy(scores, y[ids], label_smoothing=.015)
            opt.zero_grad()
            loss.backward()
            opt.step()
            correct += (scores.argmax(1) == y[ids]).sum().item()
        print(epoch, round(correct/len(y), 4), flush=True)
    torch.onnx.export(nn.Sequential(net, nn.Softmax(1)).eval(), x[:1], MODEL/'glyphs.onnx',
                      input_names=['ink'], output_names=['scores'], opset_version=17,
                      dynamic_axes={'ink': {0:'n'}, 'scores': {0:'n'}}, dynamo=False)
    (MODEL/'labels.txt').write_text(LABELS, encoding='ascii')


if __name__ == '__main__':
    records = samples(Path(sys.argv[1]))
    fixtures(records)
    if '--train' in sys.argv:
        train(records)
