using System.Reflection;
using MirrorPulse.Core.State;

namespace MirrorPulse.CloudFiles.CfSharp.Tests;

[TestClass]
public sealed class CfSharpPublicationProvenanceTests
{
    [TestMethod]
    [DataRow("CfSharp")]
    [DataRow("CfSharp.Native")]
    [DataRow("CfSharp.Storage.Sqlite")]
    public void ActualRuntimePublicationMatchesCurrentCatalogEvidence(string assemblyName)
    {
        string expected = MirrorPulseRemoteLibraryProvenance.CurrentPackageVersion + "+" + MirrorPulseRemoteLibraryProvenance.CurrentSourceCommit;
        var assembly = Assembly.Load(new AssemblyName(assemblyName));
        Assert.AreEqual(expected, assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            "New protocol evidence must identify the actual loaded SDK publication.");
    }

    [TestMethod]
    public void RetainedStableEvidenceRequiresTheOriginalVersionAndCommit()
    {
        const string previous = "de5cc9ba49ed5b6bd4b33109223da236f67bf330";
        Func<string, string, bool>[] checks = [
            MirrorPulseRemoteLibraryProvenance.IsSupported,
            MirrorPulseRemoteLibraryProvenance.SupportsDeleteReconciliation,
            MirrorPulseRemoteLibraryProvenance.SupportsPreservingDeleteRejection
        ];
        foreach (var accepts in checks)
        {
            Assert.IsTrue(accepts("1.0.0", previous));
            Assert.IsFalse(accepts("1.0.1", previous));
            Assert.IsFalse(accepts("1.0.0", "4d14960aef01529c36452a4024e24f60a0f1a4a9"));
        }
    }
}
