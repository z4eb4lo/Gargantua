"""Бесшовные плитки мелкой фактуры, общие для всех деталей."""
import pathlib

import numpy as np

from paint import bumps, clouds, noise, save

N = 512


def _once(work: pathlib.Path, name, make):
    path = work / f'tile-{name}.webp'
    make(path)
    return path


def grain(work):
    """Искровая фактура литого пластика: плитка 14 мм."""
    def make(path):
        h = np.tanh(noise(N, N, 13, 3) * .9) + .45 * np.tanh(noise(N, N, 6.5, 4))
        save(path, bumps(h * .0085, N / 14, True), 88)
    return _once(work, 'grain-n', make)


def flake(work):
    """Матовая краска с металлической крошкой: плитка 10 мм."""
    def make(path):
        h = noise(N, N, 4.5, 11) + noise(N, N, 9, 12) * .8
        save(path, bumps(h * .0026, N / 10, True), 90)
    return _once(work, 'flake-n', make)


def brushed(work):
    """Шлифовка вдоль u: нормали и блеск, плитка 24 мм."""
    def make(path):
        h = noise(N, N, 5, 21, 90) + .7 * noise(N, N, 9, 22, 60) + .5 * noise(N, N, 22, 23, 40)
        save(path, bumps(h * .0021, N / 24, True), 90)
    def shine(path):
        r = np.clip(.88 + .05 * noise(N, N, 7, 24, 70) + .03 * noise(N, N, 18, 25, 40), .6, 1)
        save(path, np.stack([np.ones_like(r), r, np.ones_like(r)], -1), 86)
    return _once(work, 'brushed-n', make), _once(work, 'brushed-orm', shine)


def cast(work):
    """Литой алюминий: пологие бугры и мелкие раковины, плитка 26 мм."""
    def make(path):
        a = noise(N, N, 9, 31)
        h = .55 * noise(N, N, 22, 32) + .5 * np.tanh(a) - .8 * np.clip(noise(N, N, 12, 33) - 1.7, 0, 1)
        save(path, bumps(h * .019, N / 26, True), 88)
    def shine(path):
        r = np.clip(.88 + .08 * clouds(N, N, 60, 34), .6, 1)
        save(path, np.stack([np.ones_like(r), r, np.ones_like(r)], -1), 84)
    return _once(work, 'cast-n', make), _once(work, 'cast-orm', shine)


def smudge(work):
    """Почти чистая гладкая поверхность: блеск слегка гуляет, плитка 90 мм."""
    def make(path):
        r = np.clip(.86 + .075 * clouds(N, N, 200, 41, 5, .62) + .03 * noise(N, N, 5, 42, 6), .5, 1)
        save(path, np.stack([np.ones_like(r), r, np.ones_like(r)], -1), 84)
    return _once(work, 'smudge-orm', make)
