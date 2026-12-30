using Diburit.ChannelTool;
using Diburit.Core.Transfer;
using Diburit.Core.Transfer.Blocks;

return args switch
{
    ["check"] => Check(),
    ["probe", var output] => MakeProbe(output),
    ["analyze", var recording] => Analyze(recording),
    ["encode", var input, var output, .. var options] => Encode(input, output, options),
    ["decode", .. var recordings] when recordings.Length > 0 => await Decode(recordings),
    _ => Usage()
};

static int Usage()
{
    Console.WriteLine("""
        probe OUT.wav                 phase 0: build the measurement recording
        analyze RECORDING.wav         phase 0: report what arrived, per profile
        encode FILE OUT.wav [--size 32|64|128] [--blocks 3,7,8]
        decode RECORDING.wav [MORE.wav ...]   rebuild files into ./received
        check                         channel simulation used by CI (needs libopencore-amrnb)
        """);
    return 2;
}

static int MakeProbe(string output)
{
    var pcm = Probe.Generate();
    WavFile.Write(output, pcm);
    Console.WriteLine($"{output}: {pcm.Length / (double)WavFile.Rate:F0} seconds");
    return 0;
}

static int Analyze(string recording)
{
    foreach (var line in Probe.Analyze(WavFile.Read(recording)))
        Console.WriteLine(line);
    return 0;
}

static int Encode(string input, string output, string[] options)
{
    var size = 64;
    HashSet<int>? wanted = null;
    for (var i = 0; i + 1 < options.Length; i += 2)
    {
        if (options[i] == "--size")
            size = int.Parse(options[i + 1]);
        else if (options[i] == "--blocks")
            wanted = options[i + 1].Split(',').Select(int.Parse).ToHashSet();
        else
            return Usage();
    }

    var blocks = BlockFile.Create(File.ReadAllBytes(input), Path.GetFileName(input), size)
        .Where(b => wanted is null || b.Kind == BlockKind.Manifest || wanted.Contains(b.Unit * BlockCodec.UnitBytes / size))
        .ToList();
    var pcm = BlockModem.Modulate(blocks);
    WavFile.Write(output, pcm);
    Console.WriteLine($"{blocks.Count} blocks, {pcm.Length / (double)WavFile.Rate:F0} seconds");
    return 0;
}

// Several recordings may be given: blocks from a retransmission complete the first one.
static async Task<int> Decode(string[] recordings)
{
    var decoder = new BlockStreamDecoder();
    var files = new Dictionary<ushort, (BlockFileAssembler Assembler, int Size)>();
    var count = 0;
    foreach (var recording in recordings)
    {
        decoder.Reset();
        var blocks = decoder.Append(WavFile.Read(recording)).Concat(decoder.Append(new short[WavFile.Rate])).ToList();
        count += blocks.Count;
        foreach (var block in blocks)
        {
            if (!files.TryGetValue(block.FileTag, out var file))
                files[block.FileTag] = file = (new BlockFileAssembler(), block.Payload.Length);

            var status = file.Assembler.Accept(block);
            if (status == BlockAcceptStatus.Completed)
            {
                var path = await ReceivedFileStore.SaveAsync(file.Assembler.CompletedFile!, "received");
                Console.WriteLine($"saved {path} ({file.Assembler.CompletedFile!.Content.Length} bytes, SHA-256 verified)");
            }
            else if (status == BlockAcceptStatus.DigestMismatch)
            {
                Console.WriteLine("SHA-256 mismatch: the data blocks were discarded.");
            }
        }
    }

    foreach (var (assembler, size) in files.Values.Where(f => f.Assembler.CompletedFile is null))
    {
        Console.WriteLine(assembler.Manifest is null
            ? $"incomplete: manifest blocks missing: {string.Join(',', assembler.MissingManifestBlocks(size))}"
            : $"incomplete {assembler.Manifest.FileName}: missing data blocks: {string.Join(',', assembler.MissingDataBlocks(size))}");
    }

    Console.WriteLine($"{count} blocks read, {decoder.FailedBlocks} beyond repair, {decoder.CorrectedBytes} bytes repaired");
    return files.Count > 0 && files.Values.All(f => f.Assembler.CompletedFile is not null) ? 0 : 1;
}

static int Check()
{
    var failures = 0;
    void Require(string name, int passed, int total, int minimum)
    {
        var ok = passed >= minimum;
        failures += ok ? 0 : 1;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}: {passed}/{total} (needs {minimum})");
    }

    // M1: the existing frame modem through G.711 + AMR 12.2.
    var frames = 0;
    for (var trial = 0; trial < 30; trial++)
    {
        var random = new Random(1000 + trial);
        var payload = new byte[256];
        random.NextBytes(payload);
        var id = new byte[16]; // fixed seeds throughout, so CI gives the same result every run
        random.NextBytes(id);
        var frame = new TransferFrame(TransferFrameType.Data, new Guid(id), 0, 1, payload);
        var pcm = new short[random.Next(0, 1600)]
            .Concat(PhoneAudio4FskModulator.EncodeFrame(frame))
            .Concat(new short[800])
            .ToArray();
        var decoded = new PhoneAudio4FskStreamDecoder().Append(PhoneChannel.Apply(pcm, PhoneChannel.Amr122, 0, trial));
        frames += decoded.Any(f => f.Payload.SequenceEqual(payload)) ? 1 : 0;
    }

    Require("frame modem, AMR 12.2", frames, 30, 29);

    // M2: blocks with 1% frame loss, and in weak reception (AMR 7.4).
    foreach (var size in BlockCodec.PayloadSizes)
    foreach (var (name, mode, loss) in new[] { ("AMR 12.2, 1% loss", PhoneChannel.Amr122, 0.01), ("AMR 7.4", PhoneChannel.Amr74, 0.0) })
    {
        var content = new byte[size * 30];
        new Random(size).NextBytes(content);
        var sent = BlockFile.Create(content, "x", size).Where(b => b.Kind == BlockKind.Data).ToList();
        var received = new BlockStreamDecoder().Append(PhoneChannel.Apply(BlockModem.Modulate(sent), mode, loss, size));
        var good = received.Count(r => sent.Any(s => s.Unit == r.Unit && s.Payload.SequenceEqual(r.Payload)));
        Require($"{size,3}-byte blocks, {name}", good, sent.Count, 29);
    }

    // A 5 KB file end to end; blocks reported missing are sent again, as the server would.
    var file = new byte[5_000];
    new Random(5).NextBytes(file);
    var all = BlockFile.Create(file, "five-kb.bin");
    var assembler = new BlockFileAssembler();
    var airtime = 0.0;
    var rounds = 0;
    for (IReadOnlyList<TransferBlock> pending = all; assembler.CompletedFile is null && rounds < 3; rounds++)
    {
        var audio = BlockModem.Modulate(pending);
        airtime += audio.Length / (double)WavFile.Rate;
        foreach (var block in new BlockStreamDecoder().Append(PhoneChannel.Apply(audio, PhoneChannel.Amr122, 0.02, 99 + rounds)))
            assembler.Accept(block);

        var missing = assembler.MissingDataBlocks(64).ToHashSet();
        pending = all.Where(b => assembler.Manifest is null && b.Kind == BlockKind.Manifest ||
                                 b.Kind == BlockKind.Data && (assembler.Manifest is null || missing.Contains(b.Unit / 2)))
            .ToList();
    }

    Require($"5 KB file, AMR 12.2, 2% loss ({rounds} round(s), {airtime / 60:F1} min)", assembler.CompletedFile is null ? 0 : 1, 1, 1);
    return failures == 0 ? 0 : 1;
}
