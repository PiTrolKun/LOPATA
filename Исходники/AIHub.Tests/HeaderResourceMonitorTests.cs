using System.Net;
using AIHub.Services;
using Lopata.Inspector;

namespace AIHub.Tests;

[TestClass]
public sealed class HeaderResourceMonitorTests
{
    [TestMethod]
    public void CpuSensorPacketRejectsStaleAndUnavailableReadings()
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        Assert.AreEqual(53.375, CpuTemperatureProtocol.Read(CpuTemperatureProtocol.Encode(now, 53.375), now));
        Assert.IsNull(CpuTemperatureProtocol.Read(CpuTemperatureProtocol.Encode(now.AddSeconds(-16), 53), now));
        Assert.IsNull(CpuTemperatureProtocol.Read(CpuTemperatureProtocol.Encode(now.AddSeconds(3), 53), now));
        Assert.IsNull(CpuTemperatureProtocol.Read(CpuTemperatureProtocol.Encode(now, null), now));
        Assert.IsNull(CpuTemperatureProtocol.Read(CpuTemperatureProtocol.Encode(now, 155), now));
        Assert.IsNull(CpuTemperatureProtocol.Read(new byte[4], now));
    }

    [TestMethod]
    public void StreamDockReadsCpuPackageFromDigitalSensorInsteadOfMotherboard()
    {
        var packet = """
            {"getAllSensorsData":{
              "Motherboard":{"CPU Package [Temperature]":[{"units":"C","value":79}]},
              "CPU [#0]: Intel Core: Enhanced":{"CPU Package [Temperature]":[{"units":"C","value":65}]},
              "CPU [#0]: Intel Core: DTS":{"CPU Package [Temperature]":[{"units":"C","value":46}]}
            }}
            """u8.ToArray();

        Assert.AreEqual(46d, StreamDockCpuTemperatureSource.ParsePackageTemperature(packet));
    }

    [TestMethod]
    public void StreamDockReadsCpuDieAndIgnoresInvalidValues()
    {
        var packet = """
            {"getAllSensorsData":{
              "CPU [#0]: AMD Ryzen: Enhanced":{"CPU (Tctl/Tdie) [Temperature]":[
                {"units":null,"value":65},{"units":"F","value":118},{"units":"C","value":155},{"units":"C","value":52.5}
              ]}
            }}
            """u8.ToArray();

        Assert.AreEqual(52.5d, StreamDockCpuTemperatureSource.ParsePackageTemperature(packet));
        Assert.IsNull(StreamDockCpuTemperatureSource.ParsePackageTemperature("""{"getAllSensorsData":{}}"""u8.ToArray()));
    }

    [TestMethod]
    public void ShowsEachConfiguredDriveOnceAndMeasuresOccupiedSpace()
    {
        var drives = HeaderResourceSampler.DiskRoots(
            [@"H:\Models", @"h:\Exports", @"E:\Images", @"C:relative", "local"]);

        CollectionAssert.AreEqual(new[] { @"H:\", @"E:\" }, drives);
        Assert.AreEqual(600L, HeaderResourceSampler.OccupiedBytes(1000, 400));
        Assert.AreEqual(0L, HeaderResourceSampler.OccupiedBytes(1000, 1000));
    }

    [TestMethod]
    [DataRow("127.0.0.1", false)]
    [DataRow("::1", false)]
    [DataRow("::ffff:127.0.0.1", false)]
    [DataRow("0.0.0.0", false)]
    [DataRow("::", false)]
    [DataRow("192.0.2.1", true)]
    public void ExcludesLoopbackAndUnspecifiedNetworkAddresses(string address, bool external)
    {
        Assert.AreEqual(external, HeaderNetworkUsage.IsExternalAddress(IPAddress.Parse(address)));
    }
}
