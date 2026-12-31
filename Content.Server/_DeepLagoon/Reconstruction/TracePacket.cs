using System.IO;
using System.IO.Compression;
using Content.Shared._DeepLagoon.Reconstruction;

namespace Content.Server._DeepLagoon.Reconstruction;

public static class TracePacket
{
    // Off the simulation thread. See ReconstructionEui.Unpack for the client half.
    public static byte[] Pack(TraceFrame frame)
    {
        using var buffer = new MemoryStream();
        using (var stream = new DeflateStream(buffer, CompressionLevel.Fastest, true))
        using (var writer = new BinaryWriter(new BufferedStream(stream, 32768)))
        {
            writer.Write(frame.Markers.Length);
            foreach (var m in frame.Markers)
            {
                writer.Write(m.Id);
                writer.Write((byte)m.Shape);
                writer.Write(m.X);
                writer.Write(m.Y);
                writer.Write(m.Angle);
                writer.Write(m.Name);
                writer.Write(m.Count);
                writer.Write(m.Parent);
            }

            WriteRows(writer, frame.Events);
            writer.Write(frame.MapEvents != null);
            if (frame.MapEvents != null)
                WriteRows(writer, frame.MapEvents);

            writer.Write(frame.Inventory.Length);
            for (var i = 0; i < frame.Inventory.Length; i++)
            {
                writer.Write(frame.Inventory[i]);
                writer.Write(i < frame.InventoryIds.Length ? frame.InventoryIds[i] : 0);
            }
            writer.Write(frame.Slots.Length);
            foreach (var slot in frame.Slots)
            {
                writer.Write(slot.Id);
                writer.Write(slot.Parent);
                writer.Write(slot.Slot);
                writer.Write(slot.Label);
            }
            writer.Write(frame.Prototypes.Count);
            foreach (var (id, prototype) in frame.Prototypes)
            {
                writer.Write(id);
                writer.Write(prototype);
            }

            // Optional private extension after the original packet. No new fields
            // in the web clip, public markers or serialized event rows.
            if (!frame.Preview)
            {
                writer.Write((byte)1);
                writer.Write(frame.Vitals.Count);
                foreach (var (id, v) in frame.Vitals)
                {
                    writer.Write(id);
                    writer.Write(v.Damage);
                    writer.Write(v.Critical);
                    writer.Write((byte)v.State);
                }
                writer.Write(frame.CombatNames.Count);
                foreach (var (id, name) in frame.CombatNames)
                {
                    writer.Write(id);
                    writer.Write(name);
                }
                foreach (var row in frame.Scene)
                    if (row.Kind == TraceKind.Damage)
                        writer.Write(frame.Damage.GetValueOrDefault(row, float.NaN));
            }
        }

        return buffer.ToArray();
    }

    private static void WriteRows(BinaryWriter writer, TraceRow[] rows)
    {
        writer.Write(rows.Length);
        foreach (var r in rows)
        {
            writer.Write(r.Time);
            writer.Write(r.Tick);
            writer.Write((byte)r.Kind);
            writer.Write(r.Actor);
            writer.Write(r.Subject);
            writer.Write(r.Target);
            writer.Write(r.Source);
            writer.Write(r.Map);
            writer.Write(r.X);
            writer.Write(r.Y);
            writer.Write(r.EndX);
            writer.Write(r.EndY);
            writer.Write(r.Text);
            writer.Write(r.Link);
            writer.Write(r.Related);
        }
    }
}
