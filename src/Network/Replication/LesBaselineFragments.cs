#nullable enable
using System;
using System.Buffers.Binary;

namespace FRFrame.Network.Replication
{
    /// <summary>Reassembles a single ordered native baseline on a negotiated LES route.</summary>
    internal struct LesBaselineFragments
    {
        internal const byte Tag = 0x7e;
        internal const int Header = 6, MaxBytes = 4096;
        private byte[]? buffer;
        private int received;

        internal static int Write(ReadOnlySpan<byte> baseline, int offset, Span<byte> packet)
        {
            if (packet.Length <= Header) return 0;
            int take = Math.Min(packet.Length - Header, baseline.Length - offset);
            packet[0] = baseline[0];
            packet[1] = Tag;
            BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(2), (ushort)baseline.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.Slice(4), (ushort)offset);
            baseline.Slice(offset, take).CopyTo(packet.Slice(Header));
            return Header + take;
        }

        internal byte[]? Add(ReadOnlySpan<byte> packet)
        {
            if (packet.Length <= Header) return null;
            int total = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(2));
            int offset = BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(4));
            var data = packet.Slice(Header);
            if (total is < 17 or > MaxBytes || offset + data.Length > total)
            {
                this = default;
                return null;
            }
            if (offset == 0)
            {
                buffer = new byte[total];
                received = 0;
            }
            if (buffer?.Length != total || offset != received)
            {
                this = default;
                return null;
            }
            data.CopyTo(buffer.AsSpan(received));
            received += data.Length;
            if (received != total) return null;
            byte[] complete = buffer;
            complete[0] = packet[0]; // Use the manager header from the current route.
            this = default;
            return complete;
        }
    }
}
