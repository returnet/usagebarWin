using System;
using System.Collections.Generic;
using System.Text;

namespace UsageBar.Core.Accounting
{
    public sealed class ProtoValue
    {
        public ulong Varint;
        public byte[] Bytes;

        public string AsUtf8String()
        {
            if (Bytes == null) return "";
            return Encoding.UTF8.GetString(Bytes);
        }
    }

    public static class ProtobufLite
    {
        public static ulong ReadVarint(byte[] data, ref int pos)
        {
            ulong n = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                if (pos >= data.Length) throw new FormatException("Truncated protobuf varint");
                byte b = data[pos++];
                n |= ((ulong)(b & 127)) << shift;
                if (b < 128) return n;
            }
            throw new FormatException("Overflowing protobuf varint");
        }

        public static Dictionary<int, ProtoValue> ReadFields(byte[] data, params int[] keepIds)
        {
            Dictionary<int, ProtoValue> result = new Dictionary<int, ProtoValue>();
            if (data == null || data.Length == 0) return result;

            HashSet<int> keep = new HashSet<int>(keepIds);
            int pos = 0;
            while (pos < data.Length)
            {
                ulong tag = ReadVarint(data, ref pos);
                int id = (int)(tag >> 3);
                int wire = (int)(tag & 7);
                if (id <= 0) throw new FormatException("Invalid protobuf field id 0");

                if (wire == 0)
                {
                    ulong val = ReadVarint(data, ref pos);
                    if (keep.Contains(id))
                    {
                        ProtoValue pv = new ProtoValue();
                        pv.Varint = val;
                        result[id] = pv;
                    }
                }
                else
                {
                    long len;
                    if (wire == 2)
                    {
                        len = (long)ReadVarint(data, ref pos);
                    }
                    else if (wire == 1)
                    {
                        len = 8;
                    }
                    else if (wire == 5)
                    {
                        len = 4;
                    }
                    else
                    {
                        throw new FormatException("Unsupported protobuf wire type: " + wire);
                    }
                    if (len < 0 || len > data.Length - pos)
                    {
                        throw new FormatException("Truncated protobuf field payload");
                    }
                    if (keep.Contains(id))
                    {
                        byte[] slice = new byte[len];
                        if (len > 0) Buffer.BlockCopy(data, pos, slice, 0, (int)len);
                        ProtoValue pv = new ProtoValue();
                        pv.Bytes = slice;
                        result[id] = pv;
                    }
                    pos += (int)len;
                }
            }
            return result;
        }
    }
}
