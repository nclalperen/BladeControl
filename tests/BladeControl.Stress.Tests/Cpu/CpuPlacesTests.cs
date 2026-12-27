using System.Buffers.Binary;
using BladeControl.Stress.Cpu;

namespace BladeControl.Stress.Tests.Cpu;

/// <summary>One thread for each physical core, on invented processors.</summary>
[TestClass]
public sealed class CpuPlacesTests
{
    [TestMethod]
    public void ThisLaptopGets24PlacesAndTheFirstOfEachFastCoreStaysFree()
    {
        IReadOnlyList<CpuPlace> places = Chosen(InventedCores.Laptop());

        int[] expected =
        [
            1, 3, 5, 7, 9, 11, 13, 15,
            16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31
        ];
        CollectionAssert.AreEqual(expected, places.Select(place => place.Processor).ToArray());
        Assert.IsTrue(places.All(place => place.Group == 0));
    }

    [TestMethod]
    public void OneKindOfCoreWithAndWithoutASecondProcessor()
    {
        CollectionAssert.AreEqual(
            new[] { 1, 3 },
            Chosen([new(0, 0, 0b0011), new(0, 0, 0b1100)]).Select(place => place.Processor).ToArray());
        CollectionAssert.AreEqual(
            new[] { 0, 1 },
            Chosen([new(0, 0, 0b01), new(0, 0, 0b10)]).Select(place => place.Processor).ToArray());
    }

    [TestMethod]
    public void TwoGroupsKeepTheirNumbers()
    {
        IReadOnlyList<CpuPlace> places = Chosen([new(0, 0, 1UL << 63), new(0, 1, 0b11)]);

        CollectionAssert.AreEqual(
            new[] { "0/63", "1/1" },
            places.Select(place => $"{place.Group}/{place.Processor}").ToArray());
    }

    [TestMethod]
    public void AListWithoutSenseGivesNoPlaces()
    {
        Assert.IsNull(CpuPlaces.Choose([]));
        Assert.IsNull(CpuPlaces.Choose([new(0, 0, 0b11), new(0, 0, 0)]));
    }

    [TestMethod]
    public void AnAnswerOfWindowsIsRead()
    {
        byte[] answer = [.. Entry(1, 0, 0b11), .. Entry(0, 1, 1UL << 40)];

        IReadOnlyList<CpuCore>? cores = CpuPlaces.Read(answer);

        Assert.IsNotNull(cores);
        CollectionAssert.AreEqual(
            new CpuCore[] { new(1, 0, 0b11), new(0, 1, 1UL << 40) }, cores.ToArray());
    }

    [TestMethod]
    public void AnAnswerThatIsNotUnderstoodIsNotGuessedAt()
    {
        byte[] good = Entry(0, 0, 0b11);

        Assert.IsNull(CpuPlaces.Read(good.AsSpan(0, good.Length - 1)));
        Assert.IsNull(CpuPlaces.Read(Changed(good, at: 0, to: 3)), "Not a core");
        Assert.IsNull(CpuPlaces.Read(Changed(good, at: 4, to: 0)), "Without a size");
        Assert.IsNull(CpuPlaces.Read(Changed(good, at: 4, to: 49)), "Longer than the answer");
        Assert.IsNull(CpuPlaces.Read(Changed(good, at: 30, to: 2)), "In two groups");
    }

    private static IReadOnlyList<CpuPlace> Chosen(IReadOnlyList<CpuCore> cores)
    {
        IReadOnlyList<CpuPlace>? places = CpuPlaces.Choose(cores);
        Assert.IsNotNull(places);
        return places;
    }

    private static byte[] Entry(byte efficiencyClass, ushort group, ulong processors)
    {
        var entry = new byte[48];
        BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(4), entry.Length);
        entry[9] = efficiencyClass;
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(30), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(32), processors);
        BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(40), group);
        return entry;
    }

    private static byte[] Changed(byte[] entry, int at, byte to)
    {
        byte[] changed = [.. entry];
        changed[at] = to;
        return changed;
    }
}
