using System.Buffers.Binary;
using System.Text;

namespace Gargantua.Core.Volume;

/// Имена миллионов файлов в UTF-8 блоками по мегабайту: вчетверо легче строк и без нагрузки на сборщик мусора.
/// Ссылка = номер блока (12 бит) + смещение (20 бит). Ноль означает «имени нет».
internal sealed class NamePool
{
    const int BlockBits = 20, BlockSize = 1 << BlockBits;

    readonly byte[]?[] _blocks = new byte[1 << (32 - BlockBits)][];
    int _used = -1;

    public ReadOnlySpan<byte> Get(uint reference)
    {
        if (reference == 0) return default;
        var block = _blocks[reference >> BlockBits].AsSpan((int)(reference & (BlockSize - 1)));
        return block.Slice(2, BinaryPrimitives.ReadUInt16LittleEndian(block));
    }

    public Writer NewWriter() => new(this);

    /// У каждого потока свой писатель и свой блок, общая только выдача блоков.
    public sealed class Writer(NamePool pool)
    {
        byte[] _block = [];
        int _index, _at = BlockSize;

        public uint Add(ReadOnlySpan<char> name)
        {
            var max = 2 + name.Length * 3;
            if (_at + max > _block.Length)
            {
                _index = Interlocked.Increment(ref pool._used);
                if (_index >= pool._blocks.Length) throw new InvalidOperationException("Слишком много имён на томе");
                pool._blocks[_index] = _block = new byte[BlockSize];
                _at = 2;
            }
            var len = Encoding.UTF8.GetBytes(name, _block.AsSpan(_at + 2));
            BinaryPrimitives.WriteUInt16LittleEndian(_block.AsSpan(_at), (ushort)len);
            var reference = ((uint)_index << BlockBits) | (uint)_at;
            _at += 2 + len;
            return reference;
        }
    }
}
