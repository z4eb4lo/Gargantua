"""Двойник железа: собирает ui/src/assets/twin.glb с нуля.

blender.exe -b --factory-startup --python tools/twin/build.py -- [--only gpu,ram] [--work папка] [--out файл] [--quick]
--only пересобирает часть деталей, остальные берутся из рабочей папки.
"""
import argparse
import importlib
import pathlib
import sys
import tempfile
import time

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

PARTS = ['gpu', 'disk_c', 'disk_e', 'ram', 'cpu', 'disk_d', 'board', 'screen']


def main():
    a = argparse.ArgumentParser(prog='build.py')
    a.add_argument('--only', default='')
    a.add_argument('--work', type=pathlib.Path, default=pathlib.Path(tempfile.gettempdir()) / 'gargantua-twin')
    a.add_argument('--out', type=pathlib.Path, default=HERE.parents[1] / 'ui' / 'src' / 'assets' / 'twin.glb')
    a.add_argument('--quick', action='store_true', help='грубая окклюзия для черновиков')
    o = a.parse_args(sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else [])
    o.work.mkdir(parents=True, exist_ok=True)

    import bake
    from model import finish, pack
    bake.ready(8 if o.quick else 40)
    for name in (o.only.split(',') if o.only else PARTS):
        if not (HERE / 'parts' / f'{name}.py').exists(): continue
        t = time.time()
        print(f'[{name}]')
        model = importlib.import_module(f'parts.{name}').build(o.work)
        finish(model, o.work, o.quick)
        print(f'  готово за {time.time() - t:.1f} с')
    pack(o.work, PARTS, o.out)


if __name__ == '__main__':
    try: main()
    except Exception:
        import traceback
        traceback.print_exc()
        sys.exit(1)
