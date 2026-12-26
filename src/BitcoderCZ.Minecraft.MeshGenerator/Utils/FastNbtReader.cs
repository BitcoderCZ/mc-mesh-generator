using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;

namespace BitcoderCZ.Minecraft.MeshGenerator.Utils;

internal ref struct FastNbtReader
{
    public const byte TagEnd = 0;
    public const byte TagByte = 1;
    public const byte TagShort = 2;
    public const byte TagInt = 3;
    public const byte TagLong = 4;
    public const byte TagFloat = 5;
    public const byte TagDouble = 6;
    public const byte TagByteArray = 7;
    public const byte TagString = 8;
    public const byte TagList = 9;
    public const byte TagCompound = 10;
    public const byte TagIntArray = 11;
    public const byte TagLongArray = 12;

    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    public FastNbtReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _position = 0;
    }

    public readonly bool IsAtEnd
        => _position >= _data.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ReadByte()
        => _data[_position++];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte ReadSByte()
        => unchecked((sbyte)_data[_position++]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short ReadShort()
    {
        var value = BinaryPrimitives.ReadInt16BigEndian(_data[_position..]);
        _position += 2;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort ReadUShort()
    {
        var value = BinaryPrimitives.ReadUInt16BigEndian(_data[_position..]);
        _position += 2;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadInt()
    {
        var value = BinaryPrimitives.ReadInt32BigEndian(_data[_position..]);
        _position += 4;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long ReadLong()
    {
        var value = BinaryPrimitives.ReadInt64BigEndian(_data[_position..]);
        _position += 8;
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> ReadStringBytes()
    {
        var length = ReadUShort();
        var slice = _data.Slice(_position, length);
        _position += length;
        return slice;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string ReadString()
    {
        var bytes = ReadStringBytes();
        return bytes.Length is 0 ? string.Empty : Encoding.UTF8.GetString(bytes);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> ReadLongArrayRawBytes(out int count)
    {
        count = ReadInt();
        var byteLength = count * 8;
        var slice = _data.Slice(_position, byteLength);
        _position += byteLength;
        return slice;
    }

    public bool TryEnterRootCompound()
    {
        if (_position >= _data.Length)
        {
            return false;
        }

        if (ReadByte() is not TagCompound)
        {
            return false;
        }

        var nameLength = ReadUShort();
        _position += nameLength;
        return true;
    }

    public void SkipPayload(byte tagType)
    {
        switch (tagType)
        {
            case TagEnd:
                break;
            case TagByte:
                _position += 1;
                break;
            case TagShort:
                _position += 2;
                break;
            case TagInt:
            case TagFloat:
                _position += 4;
                break;
            case TagLong:
            case TagDouble:
                _position += 8;
                break;
            case TagByteArray:
                {
                    var length = ReadInt();
                    _position += length;
                    break;
                }

            case TagString:
                {
                    var length = ReadUShort();
                    _position += length;
                    break;
                }

            case TagIntArray:
                {
                    var length = ReadInt();
                    _position += length * 4;
                    break;
                }

            case TagLongArray:
                {
                    var length = ReadInt();
                    _position += length * 8;
                    break;
                }

            case TagList:
                {
                    var elementType = ReadByte();
                    var count = ReadInt();
                    if (count <= 0)
                    {
                        break;
                    }

                    switch (elementType)
                    {
                        case TagByte:
                            _position += count;
                            break;
                        case TagShort:
                            _position += count * 2;
                            break;
                        case TagInt:
                        case TagFloat:
                            _position += count * 4;
                            break;
                        case TagLong:
                        case TagDouble:
                            _position += count * 8;
                            break;
                        default:
                            for (var i = 0; i < count; i++)
                            {
                                SkipPayload(elementType);
                            }

                            break;
                    }

                    break;
                }

            case TagCompound:
                {
                    while (true)
                    {
                        var childType = ReadByte();
                        if (childType is TagEnd)
                        {
                            break;
                        }

                        var nameLength = ReadUShort();
                        _position += nameLength;
                        SkipPayload(childType);
                    }

                    break;
                }

            default:
                throw new InvalidDataException($"Unknown NBT tag type {tagType}.");
        }
    }
}
