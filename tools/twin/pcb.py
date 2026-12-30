"""Рисунок печатной платы на холсте: дорожки под маской, переходные отверстия, площадки, шелкография."""
import math

import numpy as np

GOLD = dict(color='#e2ad52', metal=1., rough=.27)
TIN = dict(color='#c3c6c9', metal=1., rough=.36)


class Pcb:
    """Рука, которая рисует плату. tone — цвет меди под маской, hole — цвет глухого отверстия, white — шелкография."""

    def __init__(self, sheet, tone, hole='#050607', white='#cfd2d1', high=.028, seed=1):
        self.s, self.tone, self.hole, self.white, self.high = sheet, tone, hole, white, high
        self.rng = np.random.default_rng(seed)

    def pour(self, loops, **more): self.s.area(loops, **{'color': self.tone, 'lift': self.high * .7, **more})

    def track(self, pts, w=.13, **more): self.s.line(pts, w, **{'color': self.tone, 'lift': self.high, **more})

    def via(self, x, y, r=.24, open_=False):
        """Затянутое маской отверстие или открытое с лужёным ободком."""
        if open_: self.s.dot(x, y, r, **TIN, lift=self.high)
        else: self.s.dot(x, y, r, color=self.tone, lift=self.high)
        self.s.dot(x, y, r * .5, color=self.hole, lift=-self.high * 1.6)

    def pad(self, x, y, w, h, r=.06, gold=False): self.s.box(x, y, w, h, r, **(GOLD if gold else TIN), lift=self.high * 1.2)

    def note(self, text, x, y, cap=.9, align='c', turn=0, **more): self.s.text(text, x, y, cap, 'arialn.ttf', align, True, turn=turn, **{'color': self.white, 'rough': .6, 'lift': .012, **more})

    def frame(self, x, y, w, h, line=.13, r=0., dot=False, **more):
        """Рамка детали и метка первого вывода."""
        ink = {'color': self.white, 'rough': .6, 'lift': .012, **more}
        self.s.box(x, y, w, h, r, line, **ink)
        if dot: self.s.dot(x - w / 2 - .5, y + h / 2 - .4, .22, **ink)

    def corners(self, x, y, w, h, arm=1., line=.13, **more):
        """Уголки вместо полной рамки."""
        ink = {'color': self.white, 'rough': .6, 'lift': .012, **more}
        for a in (-1, 1):
            for b in (-1, 1):
                p = np.array([x + a * w / 2, y + b * h / 2])
                self.s.line([p - (a * arm, 0), p, p - (0, b * arm)], line, **ink)

    def snake(self, x0, x1, y, amp, pitch, w=.13, up=True):
        """Змейка выравнивания длины; возвращает точки."""
        n = max(1, int((x1 - x0) / pitch))
        pts, k = [(x0, y)], (x1 - x0) / n
        for i in range(n):
            a, b = x0 + i * k + k * .12, x0 + i * k + k * .5
            h = y + (amp if up else -amp)
            c = k * .12
            pts += [(a, y), (a + c, y + (c if up else -c)), (a + c, h - (c if up else -c)), (a + 2 * c, h), (b, h), (b + c, h - (c if up else -c)), (b + c, y + (c if up else -c)), (b + 2 * c, y)]
        return pts + [(x1, y)]


def route(a, b, lead=.5, way='y'):
    """Ломаная от a к b: прямой выход, косая под 45 градусов, прямой вход. way — ось, вдоль которой идёт дорожка."""
    a, b = np.asarray(a, float), np.asarray(b, float)
    i = 1 if way == 'y' else 0
    d = b - a
    run, off = d[i], d[1 - i]
    if abs(off) < 1e-6: return [tuple(a), tuple(b)]
    slope = min(abs(off), abs(run))
    free = abs(run) - slope
    p, q = a.copy(), b.copy()
    p[i] += math.copysign(free * lead, run)
    q[i] -= math.copysign(free * (1 - lead), run)
    return [tuple(a), tuple(p), tuple(q), tuple(b)]


def mask_edge(piece, sheet_look):
    """Плоскости и фаски платы несут рисунок, торец красится отдельно."""
    from kit import WALL
    return piece.without(WALL).of(sheet_look), piece.only(WALL)
