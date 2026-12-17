using System.Buffers.Binary;

// A floor responds to note onsets. Keep PPQ beats independently from wall time
// so a tempo change affects clip selection, not spacing on a constant-speed path.
static class TileMidi {
    const int MaxEvents = 200000;
    readonly record struct Attack(long Tick, int Pitch, int Velocity, int Track);
    readonly record struct Tempo(long Tick, int Micros);

    public static bool IsMidi(string name) => Path.GetExtension(name).ToLowerInvariant() is ".mid" or ".midi";

    public static TileScore Read(string path, CancellationToken ct) {
        using var file = File.OpenRead(path);
        if (file.Length > 16 * 1024 * 1024) throw new InvalidDataException("MIDI 文件超过 16 MB，请先截取需要的乐段。");
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return Parse(data, Path.GetFileNameWithoutExtension(path), ct);
    }

    internal static TileScore Parse(byte[] bytes, string title, CancellationToken ct = default) {
        int pos = 0, end = bytes.Length;
        InvalidDataException Bad() => new("MIDI 数据不完整或事件格式不正确，请检查文件。");
        int Next() => pos < end ? bytes[pos++] : throw Bad();
        int Data() {
            int n = Next();
            return n < 128 ? n : throw Bad();
        }
        int Short() => (Next() << 8) | Next();
        int Chunk(ReadOnlySpan<byte> tag) {
            if (end - pos < 8 || !bytes.AsSpan(pos, 4).SequenceEqual(tag)) throw Bad();
            int len = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos + 4, 4));
            pos += 8;
            if (len < 0 || len > end - pos) throw Bad();
            return pos + len;
        }
        int Variable() {
            int total = 0;
            for (int i = 0; i < 4; i++) {
                int b = Next();
                total = (total << 7) | (b & 127);
                if (b < 128) return total;
            }
            throw Bad();
        }
        int headerEnd = Chunk("MThd"u8);
        if (headerEnd - pos < 6) throw Bad();
        int format = Short(), tracks = Short(), ppq = Short();
        if (format > 1 || ppq is 0 or >= 32768)
            throw new InvalidDataException("请使用按节拍计时的标准 MIDI 0 或 1 型文件。");
        if (tracks is < 1 or > 1024 || (format == 0 && tracks != 1)) throw Bad();
        pos = headerEnd;
        var notes = new List<Attack>();
        var tempos = new List<Tempo> { new(0, 500000) };
        for (int track = 1; track <= tracks; track++) {
            end = Chunk("MTrk"u8);
            long tick = 0;
            int running = 0;
            while (pos < end) {
                ct.ThrowIfCancellationRequested();
                tick += Variable();
                if (pos >= end) throw Bad();
                int status = bytes[pos] < 0x80 ? running : Next();
                running = status < 0xf0 ? status : 0;
                if (status is 0xff or 0xf0 or 0xf7) {
                    int type = status == 0xff ? Next() : -1;
                    int length = Variable();
                    if (length > end - pos) throw Bad();
                    if (type == 0x51 && length == 3) {
                        int micros = (Next() << 16) | (Next() << 8) | Next();
                        if (micros == 0 || tempos.Count >= MaxEvents) throw Bad();
                        tempos.Add(new(tick, micros));
                    } else pos += length;
                    if (type == 0x2f) break;
                    continue;
                }
                if (status is < 0x80 or >= 0xf0) throw Bad();
                int message = status >> 4;
                int key = Data();
                if (message is 12 or 13) continue;
                int velocity = Data();
                if (message != 9 || velocity == 0 || (status & 15) == 9) continue;
                if (notes.Count >= MaxEvents) throw new InvalidDataException("MIDI 音符太多，请拆分乐段后再试。");
                notes.Add(new(tick, key, velocity, track));
            }
            pos = end;
            end = bytes.Length;
        }
        if (notes.Count == 0) throw new InvalidDataException("MIDI 里没有可用的旋律音符，鼓轨已忽略。");

        var changes = tempos.OrderBy(t => t.Tick).ToArray();
        var result = new List<TileHit>(notes.Count);
        var duration = new Dictionary<int, long>();
        double time = 0;
        long last = 0;
        int tempo = 500000, index = 0;
        void Advance(long tick) {
            time += (tick - last) * (double)tempo / (ppq * 1000.0);
            duration[tempo] = duration.GetValueOrDefault(tempo) + tick - last;
            last = tick;
        }
        foreach (var note in notes.OrderBy(n => n.Tick)) {
            while (index < changes.Length && changes[index].Tick <= note.Tick) {
                Advance(changes[index].Tick);
                tempo = changes[index++].Micros;
            }
            Advance(note.Tick);
            if (time > 3600000) throw new InvalidDataException("MIDI 超过一小时，请截取片段。");
            result.Add(new((int)Math.Round(time), note.Tick / (double)ppq, note.Pitch, note.Velocity, note.Track));
        }
        int mainTempo = last == 0 ? tempo : duration.MaxBy(p => p.Value).Key;
        return new(title, 60000000.0 / mainTempo, result.ToArray(), true);
    }
}
