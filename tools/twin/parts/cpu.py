"""Intel Core i5-11400F, LGA1200: подложка 37.5 x 37.5 мм. Крышка в +z, контактные площадки в -z. Размеры сняты с макрофотографий."""
import numpy as np

from bits import Bits
from kit import BOTTOM, arc, plate, rect, rounded
from model import Model
from paint import Sheet, gather, noise
from pcb import GOLD, Pcb, mask_edge

S, T = 37.5, 1.1
NOTCH = -9.96
PITCH = .9144
EARS = rounded([(-15.5, -17.5), (15.5, -17.5), (15.5, -8.7), (17.15, -6.9), (17.15, 6.7), (15.5, 8.7), (15.5, 17.4), (-15.5, 17.4), (-15.5, 8.7), (-17.15, 6.7), (-17.15, -6.9), (-15.5, -8.7)],
               [1., 1., 1.7, 1.5, 1.5, 1.7, 1., 1., 1.7, 1.5, 1.5, 1.7], 6)
STEP = rect(-14.75, -17.05, 14.85, 16.6, 2.6, 8)
LID = rect(-14.05, -16.5, 14.2, 16.05, 2.5, 8)


def lid_art():
    """Никелированная крышка: пескоструйное поле, гладкие фаски, лазерная маркировка."""
    s = Sheet(-17.6, -17.9, 17.6, 17.8, 38, '#c2bcb1', .25, 1.)
    s.area(rect(-12.9, -15.35, 13.05, 14.9, 1.7, 8), rough=.36, color='#b9b4aa')
    ink = dict(color='#33302c', rough=.62, metal=.25, lift=-.004)
    mono = 'lucon.ttf'
    s.text('INTEL', -8.9, 5.0, 1.36, mono, fit=5.1, **ink)
    s.dot(-2.35, 5.65, 1.12, .15, **ink); s.text('R', -2.35, 5.65, .85, 'arial.ttf', 'c', True, **ink)
    s.text('CORE', -.1, 5.0, 1.36, mono, fit=4.4, **ink)
    s.text('TM', 4.5, 5.75, .62, 'arialbd.ttf', **ink)
    s.text('i5', 6.95, 5.0, 1.36, mono, **ink)
    s.text('i5-11400F', -8.9, 2.05, 1.36, mono, fit=9.3, **ink)
    s.text('SRKP1 2.60GHZ', -8.9, -1.05, 1.36, mono, fit=13.7, **ink)
    s.text('X102K003', -8.9, -4.1, 1.36, mono, fit=8.8, **ink)
    s.dot(2.1, -3.45, 1.15, .15, **ink); s.text('e4', 2.1, -3.45, .8, 'arialbd.ttf', 'c', True, **ink)
    # дробь оставляет мелкие лунки только на поле; фаски и поясок полированы штампом
    at, X, Y = s.window(-13, -15.5, 13.2, 15)
    inside = np.clip(np.minimum(np.minimum(X + 12.9, 13.05 - X), np.minimum(Y + 15.35, 14.9 - Y)) * 2.5, 0, 1)
    grit = noise(s.h, s.w, 3.6, 12) + .7 * noise(s.h, s.w, 6.5, 13)
    s.lift[at] += grit[at] * .00095 * inside
    s.rough[at] += (noise(s.h, s.w, 7, 14)[at] * .03 * inside).astype(np.float32)
    s.lift += noise(s.h, s.w, 5, 15) * .0004
    return s.mottle(.018, 11, 16, .015)


def top_art():
    s = Sheet(-18.9, -18.9, 18.9, 18.9, 24, '#0c4a3b', .32)
    p = Pcb(s, '#10584a', hole='#06251d', white='#93a7a0', high=.014, seed=20)
    rng = p.rng
    for i in range(70):  # едва видная разводка под маской
        a, b = rng.uniform(-18, 18, 2)
        if abs(a) < 15 and abs(b) < 17: continue
        d = rng.uniform(1, 5)
        p.track([(a, b), (a, b + d)] if abs(a) > abs(b) else [(a, b), (a + d, b)], .1)
    gold = {**GOLD, 'lift': .012}
    dots = [(-5.9 + i * .5, 18.05) for i in range(25)] + [(-18, 17.95), (17.95, 17.8), (13.8, 18), (14.3, 18), (16.6, 8.1), (17.1, 8.5), (17.55, 8.1), (17.1, 7.7), (17.95, 8.0), (17.95, 7.4), (17.9, -18)]
    dots += [(-17.95, -6.8 - i * .48) for i in range(4)] + [(18.0, -13.7 - i * .42) for i in range(4)]
    for x, y in dots: s.dot(x, y, .19, **gold)
    s.area(np.array([(-18.2, -18.5), (-17.4, -18.5), (-18.2, -17.7)]), **gold)
    s.text('00393', -17.0, 14.1, 1.1, 'arialn.ttf', 'c', turn=270, color='#7f958e', gap=.08)
    s.matrix(16.35, 9.6, 1.0, 5, 8, color='#93a7a0'); s.matrix(16.35, 10.7, 1.0, 6, 8, color='#93a7a0'); s.matrix(16.35, 11.8, 1.0, 7, 8, color='#93a7a0')
    for x in (-S / 2, S / 2): s.dot(x, NOTCH, 1.15, color='#0f6a55', lift=.01)
    return s.mottle(.03, 6, 21, .015)


def lands():
    """Сетка 40 x 40 с окном под конденсаторы, срезанными углами и ключевыми пропусками; вид с изнанки."""
    out = []
    for j in range(40):
        for i in range(40):
            x, y = (i - 19.5) * PITCH, (19.5 - j) * PITCH
            if abs(x + .4) < 7.2 and abs(y - .05) < 10.8: continue
            if i + j < 4 or (39 - i) + (39 - j) < 4 or (39 - i) + j < 2: continue
            if i < 2 and 18 <= j <= 21: continue
            if j == 29 and (i < 1 or i > 38): continue
            round_ = (i > 37 and 18 <= j <= 21) or (j < 2 and 19 <= i <= 21) or (j > 37 and 18 <= i <= 20)
            out.append((x, y, round_))
    return out


def bottom_art():
    s = Sheet(-18.9, -18.9, 18.9, 18.9, 30, '#0b4437', .34)
    p = Pcb(s, '#115a4a', hole='#06251d', white='#93a7a0', high=.012, seed=33)
    rng = p.rng
    for i in range(160):
        a, b, d = rng.uniform(-18, 14), rng.uniform(-18, 17), rng.uniform(1, 4)
        p.track([(a, b), (a + d * .5, b), (a + d, b + d * .5)], .09)
    pad = np.array([(-.40, .19), (-.17, .33), (.40, .33), (.40, -.19), (.17, -.33), (-.40, -.33)])  # площадка скошена навстречу контакту
    pad = rounded(pad, [.12, .12, .1, .12, .12, .1], 2)
    for x, y, r in lands():
        if r: s.dot(x, y, .27, **{**GOLD, 'lift': .012}); continue
        tone = 1 + rng.normal(0, .012)
        s.area(pad + (x, y), color=np.clip(np.array([.90, .74, .45]) * tone, 0, 1), metal=1., rough=.36 + rng.normal(0, .02), lift=.014)
    for q in ((5.7, 9.35), (-6.75, -10.4)): s.dot(*q, .28, **{**GOLD, 'lift': .012})
    s.area(np.array([(18.3, -18.5), (18.3, -17.8), (17.7, -18.5)]), **{**GOLD, 'lift': .012})
    for (x, y, turn), kind in belly(): p.pad(x, y, *(((1.5, .7) if not turn else (.7, 1.5)) if kind == 'big' else ((.95, .4) if not turn else (.4, .95))), .05)
    for x in (-S / 2, S / 2): s.dot(x, NOTCH, 1.15, color='#0f6a55', lift=.01)
    s.lift += noise(s.h, s.w, 4, 35) * .0006
    return s.mottle(.03, 6, 34, .015)


def belly():
    """Конденсаторы в окне: ((x, y, поворот), размер), координаты вида с изнанки."""
    at = lambda px, py: ((px - 478.5) / 18.05, (356 - py) / 18.05)
    big = [(*at(x, y), 0) for y in (260, 277, 314, 330, 368, 384, 422, 438) for x in (403, 433, 528, 559)] + [(*at(x, 226), 0) for x in (412, 444, 500, 529, 559)]
    big += [(*at(x, 483), 90) for x in (512, 529, 545)] + [(*at(399, 523), 90)]
    small = [(*at(481, y), 90) for y in (268, 323, 376, 429)] + [(*at(x, y), 90) for y in (243, 295, 349, 402, 456) for x in (396, 422, 456, 501, 541, 563)]
    small += [(*at(x, 508), 90) for x in range(430, 566, 15)] + [(*at(x, 527), 90) for x in range(412, 566, 15)] + [(*at(x, 211), 0) for x in (404, 432, 458, 484, 510, 536, 562)] + [(*at(x, 476), 90) for x in (396, 418, 441, 464, 487)]
    small += [(*at(380, y), 90) for y in (216, 244, 272)] + [(*at(379, y), 0) for y in (302, 322, 348, 366, 386, 406, 426, 446, 464, 484, 504, 524)]
    return [(q, 'big') for q in big] + [(q, 'small') for q in small]


def build(work):
    m = Model('cpu', 5)
    b = Bits('cpu-parts', 24, 8, 16)
    for n, v in {'cut': ('#17806b', .55, 0), 'glue': ('#2b2c2e', .8, 0), 'cap': ('#c9b795', .5, 0), 'rib': ('#2c5fae', .45, 0)}.items(): b.sheet.swatch(n, *v)
    lid, up, down = lid_art(), top_art(), bottom_art()
    m.look('cpu-ihs', sheet=lid, ao='sheet', depth=1., fine=True)
    m.look('cpu-board', sheet=gather(down, up), ao='sheet', depth=1.)
    m.look('cpu-parts', sheet=b.sheet)

    r = .8
    bite = [tuple(q) for q in arc(S / 2, NOTCH, r, 270, 90, 12)]
    half = [(S / 2, -S / 2)] + bite + [(S / 2, S / 2)]
    edge = rounded(half + [(-x, y) for x, y in half[::-1]], ([.25] + [0] * len(bite) + [.25]) * 2, 2)
    faces, wall = mask_edge(plate([edge], 0, T, .05, .05, seg=1), 'cpu-board')
    top = faces.n.reshape(-1, 3, 3)[:, :, 2].mean(1) > 0
    parts = [up.wrap(faces.pick(top)), down.wrap(faces.pick(~top), None, (0, 0), 'x'), b.c(wall, 'cut')]

    # крышка: борт с ушками, поясок, верх с широкой мягкой фаской
    z = T + .18
    cover = [plate([EARS], z, z + 1.02, .16, .1, seg=3), plate([STEP], z + 1.0, z + 1.42, .22, seg=3, caps=(False, True)), plate([LID], z + 1.4, z + 3.08, 1.05, seg=6, caps=(False, True))]
    parts += [lid.wrap(q.without(BOTTOM)).of('cpu-ihs') for q in cover]  # изнанка легла бы на то же место листа и затемнила бы лицо
    parts.append(b.c(cover[0].only(BOTTOM), 'dark-steel'))
    parts.append(b.c(plate([rounded(EARS * (.978, .978), 0)], T, z, caps=(False, False)), 'glue'))

    # конденсаторы сверху и в окне снизу
    blue, tan, fat = b.two(1.05, .52, .38, 'rib', cap_=.2), b.two(.8, .44, .4, 'cap', cap_=.19), b.two(1.36, .74, .52, 'cap', cap_=.15)
    parts.append(blue.turn('z', 90).many([(-16.2, y, T) for y in (-9.4, -11., -12.5, -14.1)] + [(17.05, y, T) for y in (-10.1, -13.)]))
    spots = belly()
    big = [q for q, k in spots if k == 'big']
    rest = [q for q, k in spots if k != 'big']
    low = lambda piece, rows: piece.many([(x, y, 0, a) for x, y, a in rows]).turn('y', 180)
    parts += [low(fat, big), low(blue, rest[len(rest) - 15:len(rest) - 12]), low(tan, rest[:len(rest) - 15] + rest[len(rest) - 12:])]
    m.mesh('cpu', *parts)
    m.root('cpu', ('cpu-body', 'cpu', (0, 0, 0)))
    return m
