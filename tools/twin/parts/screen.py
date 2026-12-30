"""Монитор 27", 16:9: рабочее поле 597.6 x 336.15 мм, тонкая рамка, подбородок и подставка. Экран в +z.

Матрица — отдельный узел и материал screen-panel: приложение показывает на ней живую сцену. Развёртка 0..1, v = 0 внизу,
как у текстуры из render target, поэтому картинка стоит прямо без переворота."""
import tiles
from kit import block, cap, join, lathe, plate, rect, region, rounded
from model import Model

W, H = 597.6, 336.15
BORDER, LIP, CHIN = 6.2, 1.7, 17.
X, Y0, Y1 = W / 2 + BORDER + LIP, -H / 2 - BORDER - CHIN, H / 2 + BORDER + LIP   # наружные края корпуса
TABLE = Y0 - 88                                                                   # стол, на котором стоит подставка


def build(work):
    m = Model('screen', 60)
    m.look('screen-panel', color='#07080b', rough=.22, uv=True, ao='none')
    m.look('screen-glass', color='#040405', rough=.16, ao='none')
    m.look('screen-body', color='#17181b', rough=.58, tile=14, normal=tiles.grain(work), power=.7, ao='map')
    m.look('screen-metal', color='#4b4d52', rough=.42, metal=1., tile=48, normal=tiles.brushed(work)[0], orm=tiles.brushed(work)[1], power=.6, ao='map')

    panel = cap([rect(-W / 2, -H / 2, W / 2, H / 2)], 0)
    panel = panel.but(uv=(panel.p[:, :2] + (W / 2, H / 2)) / (W, H)).of('screen-panel')
    inner = rect(-X + LIP, Y0 + CHIN, X - LIP, Y1 - LIP, 1.2, 2)
    glass = cap(region(inner, rect(-W / 2, -H / 2, W / 2, H / 2)), 0).of('screen-glass')

    # корпус: рамка, тонкая задняя стенка, горб с электроникой
    outer = rect(-X, Y0, X, Y1, 3., 4)
    body = [plate(region(outer, inner), -9, 1., .45, .6, seg=2, hole=.3), plate([outer], -11.5, -8.8, 0, 2., seg=3, caps=(True, False))]
    body.append(plate([block(0, -14, 372, 214, 22, 8)], -46, -11, 0, 15, seg=6, caps=(True, False)))
    slots = [(i * 9. - 153, y) for i in range(35) for y in (62, 72)]
    dark = cap([rounded(block(0, 0, 5.2, 6.4), 1.2, 2)], -46.06, False).many([(x, y - 14) for x, y in slots])
    body.append(plate([rounded([(-21, Y0 - 3.4), (21, Y0 - 3.4), (25, Y0 + 1), (-25, Y0 + 1)], 1.4, 2)], -8, .6, .4, .4, seg=1))   # козырёк с кнопкой питания

    # металл: подбородок, шея с окном под кабели, основание
    metal = [plate([rect(-X + .5, Y0 + .5, X - .5, Y0 + CHIN + .4, (2.4, 2.4, .3, .3), 3)], -2, 2.2, 1.3, seg=3, caps=(False, True))]
    neck = region(rounded([(-41, TABLE + 4), (41, TABLE + 4), (33, 22), (-33, 22)], [2, 2, 9, 9], 5), rounded([(-17, TABLE + 62), (17, TABLE + 62), (15, TABLE + 108), (-15, TABLE + 108)], 8, 5))
    metal += [plate(neck, -84, -68, 2.4, 2.4, seg=3), plate([block(0, -14, 108, 108, 6, 4)], -69, -45, 1.5, 0, seg=2)]
    foot = rounded([(-128, -52), (128, -52), (108, 128), (-108, 128)], [20, 20, 26, 26], 8)
    metal.append(plate([foot], 0, 7.5, 2.6, .8, seg=4).turn('x', -90).at(0, TABLE, 0))
    metal.append(lathe([(46, 7.4), (46, 9.2), (44.6, 10.4), (0, 10.4)], 56).turn('x', -90).at(0, TABLE, -76))
    led = lathe([(1.1, 0), (1.1, .25), (.8, .45), (0, .45)], 14).at(X - 16, Y0 + 8, 2.)

    m.mesh('screen', join(body).of('screen-body'), join(dark, led).of('screen-glass'), join(metal).of('screen-metal'), glass)
    m.mesh('screen-panel', panel)
    m.root('screen', ('screen-body', 'screen', (0, 0, 0)), ('screen-panel', 'screen-panel', (0, 0, 0)))
    return m
