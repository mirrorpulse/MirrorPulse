using MirrorPulse.App;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class TrayProtocolTests
{
    private static readonly bool[] ExpectedCalls = [false, true, false];

    [TestMethod]
    [DataRow(0x202)]
    [DataRow(0x205)]
    [DataRow(0x7b)]
    [DataRow(0x400)]
    [DataRow(0x401)]
    public void LegacyAndVersionFourClicksIdentifyTheOwnedIcon(int code)
    {
        Assert.IsTrue(TrayProtocol.OpensWindow(1, code, false));
        Assert.IsFalse(TrayProtocol.OpensWindow(2, code, false));
        Assert.IsTrue(TrayProtocol.OpensWindow(0xfffe0001u, 0x10000 | code, true));
        Assert.IsFalse(TrayProtocol.OpensWindow(1, 0x20000 | code, true));
        Assert.IsFalse(TrayProtocol.OpensWindow(1, 0x10200, true));
    }

    [TestMethod]
    public void DpiChangesRefreshAnExistingIconAndShellLossRecreatesItOnce()
    {
        var calls = new List<bool>();
        bool present = false;
        bool Apply(bool add)
        {
            calls.Add(add);
            if (add) present = true;
            return present;
        }
        TrayProtocol.TaskbarCreated(false, Apply);
        TrayProtocol.TaskbarCreated(false, Apply);
        TrayProtocol.TaskbarCreated(true, Apply);
        CollectionAssert.AreEqual(ExpectedCalls, calls);
    }
}
