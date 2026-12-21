using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

public sealed class FrameMetrics
{
    private readonly string outputPath;
    private readonly List<FrameSample> samples = new List<FrameSample>();
    private readonly List<TickSample> slowTicks = new List<TickSample>();
    private readonly List<PacketSample> slowPackets = new List<PacketSample>();
    private readonly List<OperationSample> slowOperations = new List<OperationSample>();

    public FrameMetrics(string outputPath) { this.outputPath = outputPath; }

    public void Add(int tick, int updateSteps, double elapsedMilliseconds,
        long updateTicks, long renderTicks, long presentTicks)
    {
        samples.Add(new FrameSample(tick, updateSteps, elapsedMilliseconds,
            updateTicks, renderTicks, presentTicks));
    }

    public void AddTick(int tick, long canvasTicks, long httpTicks,
        long mainSessionTicks, long secondarySessionTicks)
    {
        if ((canvasTicks + httpTicks + mainSessionTicks + secondarySessionTicks) * 1000.0 / Stopwatch.Frequency >= 20.0)
            slowTicks.Add(new TickSample(tick, canvasTicks, httpTicks, mainSessionTicks, secondarySessionTicks));
    }

    public void AddPacket(string session, int command, long elapsedTicks)
    {
        if (elapsedTicks * 1000.0 / Stopwatch.Frequency >= 10.0)
            slowPackets.Add(new PacketSample(session, command, elapsedTicks));
    }

    public void AddOperation(string name, long elapsedTicks)
    {
        if (elapsedTicks * 1000.0 / Stopwatch.Frequency >= 5.0)
            lock (slowOperations) slowOperations.Add(new OperationSample(name, elapsedTicks));
    }

    public void Save()
    {
        string fullPath = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        using StreamWriter writer = new StreamWriter(fullPath, false);
        writer.WriteLine("Tick,UpdateSteps,ElapsedMs,UpdateMs,RenderMs,PresentMs,TotalMs");
        double scale = 1000.0 / Stopwatch.Frequency;
        foreach (FrameSample sample in samples)
        {
            double total = (sample.UpdateTicks + sample.RenderTicks + sample.PresentTicks) * scale;
            writer.WriteLine(string.Join(",",
                sample.Tick.ToString(CultureInfo.InvariantCulture),
                sample.UpdateSteps.ToString(CultureInfo.InvariantCulture),
                sample.ElapsedMilliseconds.ToString("F4", CultureInfo.InvariantCulture),
                (sample.UpdateTicks * scale).ToString("F4", CultureInfo.InvariantCulture),
                (sample.RenderTicks * scale).ToString("F4", CultureInfo.InvariantCulture),
                (sample.PresentTicks * scale).ToString("F4", CultureInfo.InvariantCulture),
                total.ToString("F4", CultureInfo.InvariantCulture)));
        }
        using StreamWriter hitchWriter = new StreamWriter(fullPath + ".hitches.csv", false);
        hitchWriter.WriteLine("Tick,CanvasMs,HttpMs,MainSessionMs,SecondarySessionMs");
        foreach (TickSample sample in slowTicks)
            hitchWriter.WriteLine(string.Join(",",
                sample.Tick.ToString(CultureInfo.InvariantCulture),
                (sample.CanvasTicks * scale).ToString("F4", CultureInfo.InvariantCulture),
                (sample.HttpTicks * scale).ToString("F4", CultureInfo.InvariantCulture),
                (sample.MainSessionTicks * scale).ToString("F4", CultureInfo.InvariantCulture),
                (sample.SecondarySessionTicks * scale).ToString("F4", CultureInfo.InvariantCulture)));
        using StreamWriter packetWriter = new StreamWriter(fullPath + ".packets.csv", false);
        packetWriter.WriteLine("Session,Command,ElapsedMs");
        foreach (PacketSample sample in slowPackets)
            packetWriter.WriteLine(string.Join(",", sample.Session,
                sample.Command.ToString(CultureInfo.InvariantCulture),
                (sample.ElapsedTicks * scale).ToString("F4", CultureInfo.InvariantCulture)));
        using StreamWriter operationWriter = new StreamWriter(fullPath + ".operations.csv", false);
        operationWriter.WriteLine("Operation,ElapsedMs");
        lock (slowOperations)
            foreach (OperationSample sample in slowOperations)
                operationWriter.WriteLine(string.Join(",", sample.Name,
                    (sample.ElapsedTicks * scale).ToString("F4", CultureInfo.InvariantCulture)));
    }

    private readonly struct TickSample
    {
        public readonly int Tick;
        public readonly long CanvasTicks, HttpTicks, MainSessionTicks, SecondarySessionTicks;
        public TickSample(int tick, long canvasTicks, long httpTicks,
            long mainSessionTicks, long secondarySessionTicks)
        {
            Tick = tick;
            CanvasTicks = canvasTicks;
            HttpTicks = httpTicks;
            MainSessionTicks = mainSessionTicks;
            SecondarySessionTicks = secondarySessionTicks;
        }
    }

    private readonly struct PacketSample
    {
        public readonly string Session;
        public readonly int Command;
        public readonly long ElapsedTicks;
        public PacketSample(string session, int command, long elapsedTicks)
        {
            Session = session;
            Command = command;
            ElapsedTicks = elapsedTicks;
        }
    }

    private readonly struct OperationSample
    {
        public readonly string Name;
        public readonly long ElapsedTicks;
        public OperationSample(string name, long elapsedTicks)
        {
            Name = name;
            ElapsedTicks = elapsedTicks;
        }
    }

    private readonly struct FrameSample
    {
        public readonly int Tick;
        public readonly int UpdateSteps;
        public readonly double ElapsedMilliseconds;
        public readonly long UpdateTicks, RenderTicks, PresentTicks;
        public FrameSample(int tick, int updateSteps, double elapsedMilliseconds,
            long update, long render, long present)
        {
            Tick = tick;
            UpdateSteps = updateSteps;
            ElapsedMilliseconds = elapsedMilliseconds;
            UpdateTicks = update;
            RenderTicks = render;
            PresentTicks = present;
        }
    }
}
