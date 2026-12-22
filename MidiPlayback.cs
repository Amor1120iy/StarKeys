using System.Buffers.Binary;
using static System.Math;

/// <summary>
/// 把任意标准 MIDI 文件改编成星奏的两条单声部轨道：
/// 主旋律 → 七声音阶录音键；和弦走向 → 尤克里里和弦键。
/// 解析时读取 note-off 得到真实时值，按速度曲线换算成毫秒，再以 Krumhansl 调性轮廓移到 C 大调/A 小调。
/// </summary>
static class MidiPlayback {
    const int MaxBytes = 16 * 1024 * 1024;
    const int MaxNotes = 25000;
    const int MaxMs = 15 * 60 * 1000;
    const int ChordWindowMs = 250;
    const int MinMelodyGapMs = 25;
    const double SwitchPenalty = 0.30;

    static readonly int[] Scale = [0, 2, 4, 5, 7, 9, 11];
    // 大七、小七、小七、大七、属七、小七、减五度；下标即游戏里的 7 个和弦键。
    static readonly int[][] ChordTones = [
        [0, 4, 7, 11], [2, 5, 9, 12], [4, 7, 11, 14], [5, 9, 12, 16],
        [7, 11, 14, 18], [9, 12, 16, 19], [11, 14, 17, 21]
    ];
    static readonly double[] MajorProfile = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
    static readonly double[] MinorProfile = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];

    readonly record struct RawNote(int Track, int Channel, int Pitch, int Velocity, long Start, long End);
    readonly record struct Tempo(long Tick, int Micros);
    readonly record struct Window(int Start, double Energy, double[] Scores);

    public static bool IsMidi(string path) => TileMidi.IsMidi(path);

    public static Song Read(string path, CancellationToken ct) {
        using var file = File.OpenRead(path);
        if (file.Length > MaxBytes) throw new InvalidDataException("MIDI 文件超过 16 MB，请先截取需要的乐段。");
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return Parse(data, Path.GetFileNameWithoutExtension(path), ct);
    }

    internal static Song Parse(byte[] bytes, string title, CancellationToken ct = default) {
        var (raw, ppq, tempos) = ReadEvents(bytes, ct);
        if (raw.Count == 0) throw new InvalidDataException("MIDI 里没有可用的旋律音符，鼓轨已忽略。");

        // 速度曲线：同一 tick 的多次变速以最后一次为准，tick 0 没有变速时补 120 BPM。
        var merged = new List<Tempo>();
        foreach (var tempo in tempos.OrderBy(t => t.Tick)) {
            if (merged.Count > 0 && merged[^1].Tick == tempo.Tick) merged[^1] = tempo;
            else merged.Add(tempo);
        }
        if (merged.Count == 0 || merged[0].Tick != 0) merged.Insert(0, new Tempo(0, 500000));
        var starts = new double[merged.Count];
        for (int i = 1; i < merged.Count; i++)
            starts[i] = starts[i - 1] + (merged[i].Tick - merged[i - 1].Tick) * merged[i - 1].Micros / (ppq * 1000.0);

        double MsAt(long tick) {
            int lo = 0, hi = merged.Count - 1;
            while (lo < hi) {
                int mid = (lo + hi + 1) / 2;
                if (merged[mid].Tick <= tick) lo = mid; else hi = mid - 1;
            }
            return starts[lo] + (tick - merged[lo].Tick) * merged[lo].Micros / (ppq * 1000.0);
        }

        long maxTick = raw.Max(n => n.End);
        double totalMs = MsAt(maxTick);
        if (totalMs > MaxMs) throw new InvalidDataException("MIDI 超过 15 分钟，请先截取需要的乐段。");
        int total = Max(1, (int)Round(totalMs));

        long bestWeight = -1;
        int mainMicros = merged[0].Micros;
        for (int i = 0; i < merged.Count; i++) {
            long next = i + 1 < merged.Count ? Min(merged[i + 1].Tick, maxTick) : maxTick;
            long weight = Max(0, next - merged[i].Tick);
            if (weight > bestWeight) { bestWeight = weight; mainMicros = merged[i].Micros; }
        }

        int tonic = DetectMajorTonic(raw);
        var lead = PickMelodyTrack(raw);
        var melodyRaw = Skyline(lead);
        var melody = new List<Note>(melodyRaw.Count);
        foreach (var n in melodyRaw) {
            ct.ThrowIfCancellationRequested();
            double startMs = MsAt(n.Start), endMs = MsAt(n.End);
            if (startMs >= MaxMs) break;
            int start = Max(0, (int)Round(startMs));
            int end = (int)Round(endMs);
            int key = MapKey(n.Pitch - tonic);
            if (melody.Count > 0 && start < melody[^1].Ms + MinMelodyGapMs) {
                var prev = melody[^1];
                if (key == prev.Key) {
                    // 极短的同音重复合并成一次按键，避免游戏来不及松开。
                    melody[^1] = prev with { Length = Max(prev.Length, end - prev.Ms) };
                    continue;
                }
                start = prev.Ms + MinMelodyGapMs;
                if (start >= MaxMs) break;
                melody[^1] = prev with { Length = Min(prev.Length, MinMelodyGapMs) };
            }
            int length = Min(Max(MinMelodyGapMs, end - start), MaxMs - start);
            melody.Add(new Note(start, Max(1, length), key));
        }
        for (int i = 0; i + 1 < melody.Count; i++) {
            var n = melody[i];
            melody[i] = n with { Length = Max(1, Min(n.Length, melody[i + 1].Ms - n.Ms)) };
        }
        if (melody.Count == 0) throw new InvalidDataException("MIDI 里没有可用于自动演奏的旋律。");

        var chords = BuildChords(raw, MsAt, tonic, total, ct);
        return new Song(title, melody.ToArray(), chords.ToArray()) {
            Bpm = 60000000.0 / mainMicros,
            Arranged = true,
            Midi = true
        };
    }

    static (List<RawNote> Notes, int Ppq, List<Tempo> Tempos) ReadEvents(byte[] bytes, CancellationToken ct) {
        int pos = 0, end = bytes.Length;
        var notes = new List<RawNote>();
        var tempos = new List<Tempo>();
        int noteOns = 0;

        InvalidDataException Bad() => new("MIDI 数据不完整或事件格式不正确，请检查文件。");
        int Next() => pos < end ? bytes[pos++] : throw Bad();
        int Data() { int b = Next(); return b < 128 ? b : throw Bad(); }
        int Short() => (Next() << 8) | Next();
        int Chunk(ReadOnlySpan<byte> tag) {
            if (end - pos < 8 || !bytes.AsSpan(pos, 4).SequenceEqual(tag)) throw Bad();
            pos += 4;
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos, 4));
            pos += 4;
            if (length < 0 || length > end - pos) throw Bad();
            end = pos + length;
            return end;
        }
        int Variable() {
            int value = 0;
            for (int i = 0; i < 4; i++) {
                int b = Next();
                value = (value << 7) | (b & 127);
                if (b < 128) return value;
            }
            throw Bad();
        }

        Chunk("MThd"u8);
        if (end - pos < 6) throw Bad();
        int format = Short(), tracks = Short(), ppq = Short();
        if (format > 1 || ppq == 0 || ppq >= 32768 || tracks < 1 || tracks > 1024 || (format == 0 && tracks != 1))
            throw new InvalidDataException("请使用按节拍计时的标准 MIDI 0 或 1 型文件。");
        pos = end;
        end = bytes.Length;

        for (int track = 1; track <= tracks; track++) {
            Chunk("MTrk"u8);
            long tick = 0;
            int running = 0;
            bool ended = false;
            var active = new Dictionary<int, (long Tick, int Velocity)>();
            while (pos < end) {
                ct.ThrowIfCancellationRequested();
                tick += Variable();
                if (pos >= end) throw Bad();
                int status = bytes[pos] < 128 ? running : Next();
                running = status < 0xF0 ? status : 0;
                if (status is 0xFF or 0xF0 or 0xF7) {
                    int type = status == 0xFF ? Next() : -1;
                    int length = Variable();
                    if (length > end - pos) throw Bad();
                    if (type == 0x51 && length == 3) {
                        int micros = (Next() << 16) | (Next() << 8) | Next();
                        if (micros == 0 || tempos.Count >= 200000) throw Bad();
                        tempos.Add(new Tempo(tick, micros));
                    } else pos += length;
                    if (type == 0x2F) { ended = true; break; }
                    continue;
                }
                if (status < 0x80 || status >= 0xF0) throw Bad();
                int message = status >> 4, channel = status & 15, key = Data();
                if (message is 12 or 13) continue;
                int velocity = Data();
                if (message == 9 && velocity > 0) {
                    if (channel == 9) continue;
                    if (++noteOns > MaxNotes) throw new InvalidDataException("MIDI 音符超过 25,000 个，请先截取需要的乐段。");
                    int id = (channel << 7) | key;
                    if (active.TryGetValue(id, out var old))
                        notes.Add(new RawNote(track, channel, key, old.Velocity, old.Tick, Max(tick, old.Tick + 1)));
                    active[id] = (tick, velocity);
                } else if (message == 8 || (message == 9 && velocity == 0)) {
                    if (channel == 9) continue;
                    int id = (channel << 7) | key;
                    if (active.Remove(id, out var start))
                        notes.Add(new RawNote(track, channel, key, start.Velocity, start.Tick, Max(tick, start.Tick + 1)));
                }
            }
            pos = end;
            if (!ended) throw Bad();
            // 没有写 note-off 的音符按延音到轨道末尾处理，避免整首曲子直接丢失。
            foreach (var pair in active)
                notes.Add(new RawNote(track, pair.Key >> 7, pair.Key & 127, pair.Value.Velocity, pair.Value.Tick, Max(tick, pair.Value.Tick + 1)));
            end = bytes.Length;
        }
        return (notes, ppq, tempos);
    }

    static int Mod(int value, int modulus) => ((value % modulus) + modulus) % modulus;

    static int DetectMajorTonic(List<RawNote> notes) {
        var hist = new double[12];
        foreach (var n in notes) hist[Mod(n.Pitch, 12)] += (n.End - n.Start) * n.Velocity;
        if (hist.Sum() <= 0) return 0;
        double best = double.NegativeInfinity;
        int tonic = 0;
        bool minor = false;
        for (int t = 0; t < 12; t++) {
            double majorScore = Correlate(hist, MajorProfile, t);
            if (majorScore > best) { best = majorScore; tonic = t; minor = false; }
            double minorScore = Correlate(hist, MinorProfile, t);
            if (minorScore > best) { best = minorScore; tonic = t; minor = true; }
        }
        if (best < 0.25) return 0;
        return minor ? (tonic + 3) % 12 : tonic;
    }

    static double Correlate(double[] hist, double[] profile, int tonic) {
        double meanA = hist.Average(), meanB = profile.Average();
        double num = 0, da = 0, db = 0;
        for (int pc = 0; pc < 12; pc++) {
            double a = hist[pc] - meanA, b = profile[Mod(pc - tonic, 12)] - meanB;
            num += a * b; da += a * a; db += b * b;
        }
        return da <= 1e-12 || db <= 1e-12 ? 0 : num / Sqrt(da * db);
    }

    static List<RawNote> PickMelodyTrack(List<RawNote> notes) {
        var groups = notes.GroupBy(n => n.Track).Select(g => g.ToList()).ToList();
        if (groups.Count == 1) return groups[0];
        int maxCount = groups.Max(g => g.Count);
        var best = groups[0];
        double bestScore = double.NegativeInfinity;
        foreach (var g in groups) {
            var pitches = g.Select(n => n.Pitch).OrderBy(p => p).ToArray();
            double median = pitches[pitches.Length / 2];
            var line = g.GroupBy(n => n.Start).OrderBy(x => x.Key).Select(x => x.Max(n => n.Pitch)).ToArray();
            int moves = 0, steps = 0;
            for (int i = 1; i < line.Length; i++) {
                int delta = Abs(line[i] - line[i - 1]);
                if (delta == 0) continue;
                moves++;
                if (delta <= 7) steps++;
            }
            double stepRatio = moves == 0 ? 0 : steps / (double)moves;
            double score = median + 12 * stepRatio + 5 * (g.Count / (double)maxCount);
            if (score > bestScore) { bestScore = score; best = g; }
        }
        return best;
    }

    static List<RawNote> Skyline(List<RawNote> track) {
        var ordered = track.OrderBy(n => n.Start).ThenByDescending(n => n.Pitch).ThenByDescending(n => n.Velocity);
        var line = new List<RawNote>();
        RawNote? current = null;
        foreach (var n in ordered) {
            if (current is not RawNote c) { current = n; continue; }
            if (n.Start < c.End) {
                // 高音还在持续时，下面同时按下的和弦音或伴奏音都不进入主旋律。
                if (n.Pitch < c.Pitch || (n.Pitch == c.Pitch && n.Start == c.Start)) continue;
                line.Add(c with { End = n.Start });
            } else line.Add(c);
            current = n;
        }
        if (current is RawNote last) line.Add(last);
        return line;
    }

    static int MapKey(int pitch) {
        int pc = Mod(pitch, 12), key = 0, best = 99;
        for (int k = 0; k < 7; k++) {
            int distance = Abs(Scale[k] - pc);
            if (distance < best) { best = distance; key = k; }
        }
        return key;
    }

    static List<Note> BuildChords(List<RawNote> notes, Func<long, double> msAt, int tonic, int total, CancellationToken ct) {
        // 预计算每个音符的起止毫秒并按起点排序，避免在 250ms 窗口循环里重复二分查找速度曲线。
        var starts = new double[notes.Count];
        var ends = new double[notes.Count];
        for (int i = 0; i < notes.Count; i++) {
            starts[i] = msAt(notes[i].Start);
            ends[i] = msAt(notes[i].End);
        }
        var order = Enumerable.Range(0, notes.Count).OrderBy(i => starts[i]).ToArray();
        var windows = new List<Window>();
        int firstNoteMs = Max(0, (int)Floor(starts[order[0]]));
        for (int t = firstNoteMs; t < total; t += ChordWindowMs) {
            ct.ThrowIfCancellationRequested();
            int winEnd = Min(total, t + ChordWindowMs);
            var chroma = new double[12];
            double energy = 0;
            foreach (int i in order) {
                if (starts[i] >= winEnd) break;
                if (ends[i] <= t) continue;
                double overlap = Min(ends[i], winEnd) - Max(starts[i], t);
                if (overlap <= 0) continue;
                // 低音和高音同样重要，但低音区适当加权，让根音在转位中也能被识别出来。
                var n = notes[i];
                double weight = overlap / 1000.0 * (n.Velocity / 127.0) * (1.0 + Max(0, 60 - n.Pitch) / 48.0);
                chroma[Mod(n.Pitch - tonic, 12)] += weight;
                energy += weight;
            }
            var scores = new double[7];
            double max = 0;
            if (energy > 0) {
                for (int k = 0; k < 7; k++) {
                    double sum = 0;
                    foreach (int tone in ChordTones[k]) sum += chroma[Mod(tone, 12)];
                    sum += 0.15 * chroma[Mod(ChordTones[k][0], 12)];
                    scores[k] = sum / Sqrt(ChordTones[k].Length);
                    max = Max(max, scores[k]);
                }
                if (max > 0) for (int k = 0; k < 7; k++) scores[k] /= max;
            }
            windows.Add(new Window(t, energy, scores));
        }
        int first = windows.FindIndex(w => w.Energy > 1e-9);
        int last = windows.FindLastIndex(w => w.Energy > 1e-9);
        if (first < 0) return [new Note(0, Max(1, total), 0)];
        int count = last - first + 1;
        var dp = new double[count, 7];
        var back = new int[count, 7];
        for (int k = 0; k < 7; k++) dp[0, k] = windows[first].Scores[k];
        for (int i = 1; i < count; i++) {
            for (int k = 0; k < 7; k++) {
                double best = double.NegativeInfinity;
                int prev = 0;
                for (int p = 0; p < 7; p++) {
                    double value = dp[i - 1, p] - (p == k ? 0 : SwitchPenalty);
                    if (value > best) { best = value; prev = p; }
                }
                dp[i, k] = best + windows[first + i].Scores[k];
                back[i, k] = prev;
            }
        }
        int state = 0;
        for (int k = 1; k < 7; k++) if (dp[count - 1, k] > dp[count - 1, state]) state = k;
        var states = new int[count];
        for (int i = count - 1; i >= 0; i--) {
            states[i] = state;
            if (i > 0) state = back[i, state];
        }

        var chords = new List<Note>();
        int segStart = -1, segState = -1;
        void Add(int start, int end) {
            end = Min(end, total);
            if (end <= start || (chords.Count > 0 && start <= chords[^1].Ms)) return;
            chords.Add(new Note(start, Max(1, end - start), segState));
        }
        for (int i = 0; i < count; i++) {
            var w = windows[first + i];
            if (w.Energy <= 1e-9) {
                if (segStart >= 0) { Add(segStart, w.Start); segStart = -1; }
                continue;
            }
            if (segStart < 0 || segState != states[i]) {
                if (segStart >= 0) Add(segStart, w.Start);
                segStart = w.Start;
                segState = states[i];
            }
        }
        if (segStart >= 0) Add(segStart, Min(total, windows[last].Start + ChordWindowMs));
        if (chords.Count == 0) chords.Add(new Note(firstNoteMs, Max(1, total - firstNoteMs), 0));
        return chords;
    }
}
