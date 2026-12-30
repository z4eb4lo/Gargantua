"""Corsair Force GT 240 ГБ: красный алюминиевый корпус 2.5", 69.85 x 100 x 9.5 мм. Разъём смотрит в -y."""
import numpy as np

import tiles
from bits import Bits, sata
from kit import BOTTOM, TOP, bar, block, cap, disc, dish, join, lathe, minus, plate, rect, region
from model import Model
from paint import Sheet

W, H, T = 69.85, 100., 9.5
Z0, Z1 = -T / 2, T / 2
SEAM = -2.95                    # стык крышки и донца
HOLES_Y = (-36., 40.6)          # крепёж по SFF-8201
HOLE_Z = Z0 + 3.


def label():
    s = Sheet(-24.4, -31, 24.4, 31, 28, '#0a0a0c', .36)
    white, orange = '#f1f0ec', '#e2480f'
    # верх: имя марки обычным набором, интерфейс, объём
    s.text('CORSAIR', -21.4, 23.6, 4.3, 'framd.ttf', gap=.28, color=white, rough=.42)
    s.text('SATA 3', -21.4, 13.4, 3.3, 'verdanab.ttf', gap=.12, wide=1.06, color=orange, rough=.42)
    s.text('SOLID-STATE DRIVE', -21.4, 9.3, 2.05, 'verdanab.ttf', fit=28.6, color=white, rough=.42)
    s.box(-7.2, .6, 28.4, 12.6, .5, color=white, rough=.46)
    a = s.text('240', -19.9, -2.15, 5.6, 'verdanab.ttf', fit=15.6, color='#0b0b0d', rough=.4)
    s.text('GB', -19.9 + a + .5, -2.15, 5.6, 'verdana.ttf', fit=9.2, color='#0b0b0d', rough=.4)
    s.text('WARRANTY VOID IF REMOVED', -21.4, -9.3, 1.32, 'arialbd.ttf', fit=28.6, gap=.1, color=white, rough=.42)
    # правый столбец читается сверху вниз
    s.text('FORCE', 9.4, 28.2, 9.3, 'ariblk.ttf', turn=270, fit=33.2, wide=1.1, color=white, rough=.42)
    s.text('SERIES', 21.2, 27.9, 1.5, 'arialbd.ttf', turn=270, gap=.62, color='#b9b8b4', rough=.42)
    s.box(14.05, -10.2, 11.2, 9.6, .35, color=orange, rough=.42)
    s.text('GT', 10.15, -10.2, 7.0, 'ariblk.ttf', 'c', turn=270, fit=8.4, color='#0b0b0d', rough=.4)
    # низ: полоса и белое поле со служебными надписями
    s.box(0, -15.7, 60, 1.2, color=orange, rough=.42)
    s.box(0, -23.9, 60, 15.2, color='#eceae5', rough=.5)
    ink = dict(color='#101012', rough=.45)
    s.text('CE', -20.6, -21.1, 3.1, 'GOTHIC.TTF', wide=1.05, **ink)
    s.text('FC', -12.4, -21.1, 3.1, 'arialbd.ttf', **ink)
    s.dot(-1.6, -19.55, 1.75, .24, **ink)
    s.line([(-2.45, -19.6), (-1.75, -20.35), (-.6, -18.85)], .34, **ink)
    s.text('N17853', -1.6, -22.35, .72, 'arial.ttf', 'c', **ink)
    s.text('RoHS', 4.4, -20.9, 1.5, 'arialbd.ttf', **ink)
    s.text('COMPLIANT', 4.4, -22.3, .74, 'arial.ttf', fit=5.2, **ink)
    s.bin(19.6, -19.5, **ink)
    s.text('PART NUMBER: CSSD-F240GBGT-BK', -21.4, -24.8, 1.12, 'arial.ttf', gap=.04, **ink)
    s.bars(-21.4, -28.3, 34.5, 2.75, 240, **ink)
    s.text('11330549400007040331', -21.4, -29.9, 1.02, 'arial.ttf', gap=.3, fit=34.5, **ink)
    s.text('MADE IN TAIWAN', 22.6, -29.9, .86, 'arial.ttf', 'r', **ink)
    s.matrix(15.6, -28.4, 3.9, 5, 16, **ink)
    s.box(0, 0, 48.0, 61.2, 2.2, .12, color='#26262a', alpha=.7)
    return s.mottle(.012, 14, 3, .022)


def spec():
    """Наклейка на донце."""
    s = Sheet(-20, -13, 20, 13, 24, '#e9e8e4', .52, mirror=True)
    ink = dict(color='#17171a', rough=.5)
    s.text('FORCE SERIES GT', -18, 8.6, 2.5, 'arialbd.ttf', **ink)
    s.text('240GB SATA 6Gb/s SSD', -18, 5.2, 1.7, 'arial.ttf', **ink)
    for i, t in enumerate(('MODEL: CSSD-F240GBGT-BK', 'DC 5V  1.0A', 'FIRMWARE: 5.24', 'S/N: 11330549400007040331')): s.text(t, -18, 1.9 - i * 2.2, 1.15, 'arial.ttf', **ink)
    s.bars(-18, -11, 27, 3.4, 77, **ink)
    s.matrix(10.6, -10.8, 7.2, 9, 20, **ink)
    s.box(0, 0, 38.6, 24.6, 1., .14, **ink)
    return s.mottle(.01, 9, 8, .02)


def build(work):
    m = Model('disk_c', 10)
    art, back = label(), spec()
    b = Bits('disk-C-parts', 40, 24, 12)
    m.look('disk-C-label', sheet=art, ao='none')
    m.look('disk-C-spec', sheet=back, ao='none')
    m.look('disk-C-case', color='#bd1219', rough=.36, metal=1., tile=11, normal=tiles.flake(work), power=.9, ao='map', depth=1., fine=True,
           more={'KHR_materials_clearcoat': {'clearcoatFactor': .55, 'clearcoatRoughnessFactor': .22}})  # окрашенный оксид над металлом: блик поверх красного остаётся белым
    m.look('disk-C-base', color='#b9bcc0', rough=.42, metal=1., tile=24, normal=tiles.brushed(work)[0], orm=tiles.brushed(work)[1], ao='map', depth=1., more={'KHR_materials_anisotropy': {'anisotropyStrength': .5}})
    m.look('disk-C-parts', sheet=b.sheet)

    body = block(0, 0, W, H, 2.3, 5)
    inner = block(0, 0, W - 2.8, H - 2.8, 1.2, 3)
    notch = rect(-24.6, -60, 17.9, -43.2)
    slots = [rect(-40, -45, -30, 45), rect(30, -45, 40, 45)]

    case = [plate([body], 3.3, Z1, top=.95, seg=4)]
    walls = minus([body], [inner], [notch], *[[q] for q in slots])
    case.append(plate(walls, SEAM + .08, 3.3, caps=(True, False)))
    # боковины с резьбовыми отверстиями
    span = rect(-45, SEAM + .08, 45, 3.3)
    side = plate(region(span, *[disc(y, HOLE_Z + 1.35, 1.5, 24) for y in HOLES_Y]), W / 2 - 1.4, W / 2, hole=.22, caps=(False, True))
    side = side.turn('x', 90).turn('z', 90)  # (y, z) чертежа -> (y, z) детали, нормаль в +x
    bore = lathe([(1.5, 0), (1.42, -.2), (1.42, -3.2), (0, -3.2)], 24).turn('y', 90)
    for s in (1, -1):
        q = side if s > 0 else side.turn('z', 180)
        case.append(q)
    # донце чуть меньше крышки, шов читается тёмной линией
    foot = block(0, 0, W - .16, H - .16, 2.2, 5)
    drills = [disc(x, y, 1.5, 24) for x in (-30.86, 30.86) for y in HOLES_Y]
    wells = [disc(x, y, 2.75, 28) for x in (-30.2, 30.2) for y in (-46., 46.4)]
    base = plate(region(foot, *drills, *wells), -SEAM, T / 2, top=.55, hole=.3, seg=3).turn('y', 180)

    parts = []
    core = plate(minus([block(0, 0, W - 2.7, H - 2.7, 1, 2)], [notch]), SEAM - .05, 3.35)
    parts.append(b.c(core, 'deep'))
    for s in (1, -1):
        for y in HOLES_Y: parts.append(b.c((bore if s > 0 else bore.turn('z', 180)).at(s * (W / 2 - .05), y, HOLE_Z + 1.35), 'dark-steel'))
    for x in (-30.86, 30.86):
        for y in HOLES_Y: parts.append(b.c(lathe([(1.5, 0), (1.42, -.2), (1.42, -2.6), (0, -2.6)], 24).turn('y', 180).at(x, y, Z0 + .05), 'dark-steel'))
    for x in (-30.2, 30.2):
        for y in (-46., 46.4):
            parts.append(b.c(lathe([(2.75, 0), (2.75, -.85), (0, -.85)], 28).turn('y', 180).at(x, y, Z0 + .28), 'dark-steel'))
            parts.append(b.screw(4.6, 1.0, 'phillips').turn('z', 25 + x).turn('y', 180).at(x, y, Z0 + 1.12))
    parts.append(sata(b.c).at(0, -44.2, .3))
    # полка разъёма закрывает изнанку донца и крышки
    shelf = plate([rect(-24.55, -49.3, 17.85, -43.2, .3, 2)], 0, .3, .12, seg=1)
    parts += [b.c(shelf.at(0, 0, SEAM + .06), 'black'), b.c(shelf.at(0, 0, 3.02).flip('z').at(0, 0, 6.3), 'black')]

    film = plate([block(.4, 2.6, 48.8, 62, 2.6, 5)], Z1, Z1 + .11, top=.07, seg=1, caps=(False, True))
    film = art.wrap(film.at(-.4, -2.6)).at(.4, 2.6).of('disk-C-label')
    paper = plate([block(0, 0, 40, 26, 1.2, 4)], -Z0, -Z0 + .1, top=.06, seg=1, caps=(False, True)).turn('y', 180)
    paper = back.wrap(paper).at(0, 6).of('disk-C-spec')

    m.mesh('disk-C', join(case).of('disk-C-case'), base.of('disk-C-base'), *parts, film, paper)
    m.root('disk-C', ('disk-C-body', 'disk-C', (0, 0, 0)))
    return m
