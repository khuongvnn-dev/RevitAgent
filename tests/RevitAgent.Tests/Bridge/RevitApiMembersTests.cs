using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Mep;
using Xunit.Abstractions;

namespace RevitAgent.Tests.Bridge;

/// <summary>Runs where the reference assemblies of the Revit API are in the NuGet cache (after a build of the Bridge).</summary>
public sealed class RevitApiFactAttribute : FactAttribute
{
    public RevitApiFactAttribute()
    {
        if (RevitApiMembersTests.Assemblies.Count == 0)
        {
            Skip = "No Nice3point.Revit.Api.RevitAPI package in the NuGet cache: build the Bridge first.";
        }
    }
}

/// <summary>
/// The allowlist of member paths (ADR-008) against the real Revit API of every year the Bridge is built for. The API is only read as
/// metadata, nothing of it is loaded.
/// </summary>
public class RevitApiMembersTests(ITestOutputHelper output)
{
    /// <summary>Later words of a name that would mean a change if they came first.</summary>
    private static readonly HashSet<string> WriteWords = new(StringComparer.Ordinal)
    {
        "Apply", "Clear", "Close", "Commit", "Create", "Delete", "Execute", "Flip", "Modify", "Move", "Purge", "Refresh", "Regenerate", "Relinquish",
        "Reload", "Remove", "Reset", "Roll", "Run", "Save", "Synchronize", "Toggle", "Unload", "Update", "Upgrade",
    };

    /// <summary>
    /// The readable methods with such a word, looked at one by one on 2026-12-27: each only answers a question. A year that adds one
    /// fails the test below until a person has read its documentation and put it here, or denied it in MemberReadPolicy.
    /// </summary>
    private static readonly HashSet<string> Reviewed = new(StringComparer.Ordinal)
    {
        "DirectShape.CanCreateParts", "DirectShapeType.CanCreateParts", "FabricationPart.CanFlipPart", "FailureHandlingOptions.GetClearAfterRollback",
        "FailuresAccessor.CanCommitPendingTransaction", "FailuresAccessor.CanRollBackPendingTransaction", "ImageType.CanReload",
        "RebarConstraint.IsUsingClearBarSpacing", "RebarCurvesData.GetRebarUpdateCurvesData", "RebarTrimExtendData.GetRebarUpdateCurvesData",
        "SpotDimension.CanFlip", "SynchronizeWithCentralOptions.GetRelinquishOptions", "View.CanModifyDetailLevel", "View.CanModifyDisplayStyle",
        "View.CanModifyViewDiscipline", "View3D.CanResetCameraTarget", "View3D.CanSaveOrientation", "View3D.CanToggleBetweenPerspectiveAndIsometric",
    };

    internal static IReadOnlyDictionary<string, string> Assemblies { get; } = Find();

    [RevitApiFact]
    public void ReadableMethods_AreQuestions_InEveryYear()
    {
        var unknown = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (year, file) in Assemblies)
        {
            var methods = Members(file).Where(m => m.IsMethod).ToList();
            var readable = methods.Where(m => MemberReadPolicy.AllowsName(m.Name, true)).ToList();
            output.WriteLine($"{year}: {readable.Count} of {methods.Count} methods without arguments are readable");

            Assert.True(readable.Count > 500, year);
            Assert.All(readable, m => Assert.Matches("^(Get|Is|Has|Can)([A-Z0-9_]|$)", m.Name));
            unknown.UnionWith(readable.Where(m => Words(m.Name).Skip(1).Any(WriteWords.Contains)).Select(m => m.Type + "." + m.Name).Where(m => !Reviewed.Contains(m)));
        }

        Assert.True(unknown.Count == 0, $"Readable members nobody has reviewed: {string.Join(", ", unknown)}");
    }

    [RevitApiFact]
    public void MembersThatChangeTheModelOrTheSession_AreRefused_InEveryYear()
    {
        string[] changing =
        [
            "Document.Close", "Document.Save", "Document.Regenerate", "Transaction.Start", "Transaction.Commit", "Transaction.RollBack", "RevitLinkType.Reload",
            "Group.UngroupMembers", "Parameter.ClearValue", "AssemblyInstance.Disassemble", "FamilyInstance.flipFacing", "FamilyInstance.flipHand", "Wall.Flip",
            "ConnectorSet.Clear", "ParameterSet.Clear", "FabricationConfiguration.ReloadConfiguration", "PrintManager.SubmitPrint", "ElementType.Duplicate",
        ];
        foreach (var (year, file) in Assemblies)
        {
            var methods = Members(file, everyMethod: true).Where(m => m.IsMethod).Select(m => m.Type + "." + m.Name).ToHashSet();
            var present = changing.Where(methods.Contains).ToList();

            Assert.True(present.Count >= changing.Length - 3, $"{year} has only {string.Join(", ", present)}"); // the list is of real members
            Assert.All(present, m => Assert.False(MemberReadPolicy.AllowsName(m[(m.IndexOf('.') + 1)..], true), year + " " + m));
        }
    }

    [RevitApiFact]
    public void MembersOfTheRecipes_ExistAndAreReadable()
    {
        (string Member, bool IsMethod)[] used =
        [
            ("MEPCurve.ConnectorManager", false), ("FamilyInstance.MEPModel", false), ("MEPModel.ConnectorManager", false), ("ConnectorManager.Connectors", false),
            ("ConnectorManager.UnusedConnectors", false), ("ConnectorSet.Size", false), ("Viewport.GetBoxCenter", true), ("Viewport.GetBoxOutline", true),
            ("Viewport.GetLabelOutline", true), ("Viewport.ViewId", false), ("View.CropBox", false), ("View.Scale", false),
            ("Element.GetTypeId", true), ("HostObjAttributes.GetCompoundStructure", true), ("CompoundStructure.GetLayers", true), ("CompoundStructure.GetWidth", true),
            ("CompoundStructureLayer.Function", false), ("CompoundStructureLayer.MaterialId", false), ("CompoundStructureLayer.Width", false), ("Segment.GetSizes", true),
        ];
        foreach (var (year, file) in Assemblies)
        {
            var members = Members(file).Select(m => (m.Type + "." + m.Name, m.IsMethod)).ToHashSet();
            Assert.All(used, m => Assert.True(members.Contains(m) && MemberReadPolicy.AllowsName(m.Member[(m.Member.IndexOf('.') + 1)..], m.IsMethod), year + " " + m.Member));
        }
    }

    [RevitApiFact]
    public void MembersThatRevit2025And2026Added_FollowTheSameRule()
    {
        Assert.True(MemberReadPolicy.AllowsName("SheetCollectionId", false));
        Assert.True(MemberReadPolicy.AllowsName("ViewPosition", false));
        Assert.True(MemberReadPolicy.AllowsName("GetPlacedViewportIdsForViewPosition", true));
        if (Assemblies.TryGetValue("2022", out var first) && Assemblies.TryGetValue("2026", out var last))
        {
            var old = Members(first).ToHashSet();
            var added = Members(last).Where(m => !old.Contains(m)).ToList();
            var refused = added.Where(m => !MemberReadPolicy.AllowsName(m.Name, m.IsMethod)).ToList();
            output.WriteLine($"{added.Count} members since 2022, refused by name: {string.Join(", ", refused.Select(m => m.Type + "." + m.Name))}");
            Assert.Contains(("ViewSheet", "SheetCollectionId", false), added);
        }
    }

    [RevitApiFact]
    public void KnownLengths_AreNumbersOfTheApi_InEveryYear()
    {
        foreach (var (year, file) in Assemblies)
        {
            var numbers = Members(file, returnTypes: ["Double"]).Select(m => m.Type + "." + m.Name).ToHashSet();
            Assert.All(MemberUnits.Lengths, m => Assert.True(numbers.Contains(m), year + " " + m));
        }
    }

    [RevitApiFact]
    public void CalculatedMembersOfANetwork_AreRealOnes_AndNoNewOneIsMissing()
    {
        // Looked at on 2026-12-27: what a family assigns, and connections. A year that adds a flow or a pressure fails this until somebody has put it into MepCalculated or here.
        string[] reviewed =
        [
            "Connector.AssignedDuctFlowConfiguration", "Connector.AssignedDuctLossMethod", "Connector.AssignedFlow", "Connector.AssignedFlowDirection", "Connector.AssignedFlowFactor",
            "Connector.AssignedLossCoefficient", "Connector.AssignedPipeFlowConfiguration", "Connector.AssignedPipeLossMethod", "Connector.AssignedPressureDrop", "Connector.AssignedKCoefficient",
            "Connector.AssignedFixtureUnits", "MechanicalSystem.IsPressureDropServerMissing", "PipingSystem.IsPressureDropServerMissing", "PipingSystem.IsFlowServerMissing",
        ];
        foreach (var (year, file) in Assemblies)
        {
            var members = Members(file).Where(m => MemberReadPolicy.AllowsName(m.Name, m.IsMethod)).Select(m => (m.Type, m.Name)).ToHashSet();
            Assert.All(MepCalculated.Members.SelectMany(t => t.Value.Select(n => (t.Key, n))), m => Assert.Contains(m, members));

            var missed = members.Where(m => MepCalculated.Members.ContainsKey(m.Type) && Regex.IsMatch(m.Name, "Flow|Pressure|Velocity|Friction|Reynolds|Demand|Coefficient|Loss|FixtureUnits")
                && !MepCalculated.IsMember(m.Type, m.Name) && !reviewed.Contains(m.Type + "." + m.Name)).ToList();
            Assert.True(missed.Count == 0, $"Revit {year}: calculated or not? {string.Join(", ", missed)}");
        }
    }

    [RevitApiFact]
    public void NamesOfEnumerationsThatContractsWritesAsText_AreRealOnes_InEveryYear()
    {
        foreach (var (year, file) in Assemblies)
        {
            var missing = MepCalculated.Categories.Except(EnumNames(file, "BuiltInCategory")).ToList();
            Assert.True(year == "2022" ? missing.Count <= 3 : missing.Count == 0, $"Revit {year} has no category {string.Join(", ", missing)}");
            output.WriteLine($"{year}: not there: {string.Join(", ", missing)}");
            Assert.Contains(CalculationPause.None, EnumNames(file, "SystemCalculationLevel"));
            Assert.Superset(new HashSet<string> { "OwnedByOtherUser", "OwnedByCurrentUser", "NotOwned" }, EnumNames(file, "CheckoutStatus"));
            Assert.Superset(new HashSet<string> { "DeletedInCentral", "UpdatedInCentral", "NotYetInCentral" }, EnumNames(file, "ModelUpdatesStatus"));
        }
    }

    [RevitApiFact]
    public void VectorsOfTheApi_AreDirectionsOrReviewed_InEveryYear()
    {
        // XYZ and UV members whose name sounds like a direction and is none: they keep the millimetres of a point.
        string[] reviewed = ["DirectionOrigin", "ForceVector", "ForceVector1", "ForceVector2", "ForceVector3", "MomentVector", "MomentVector1", "MomentVector2"];
        string[] sound = ["Direction", "Orientation", "Normal", "Axis", "Basis", "Vec", "Dir", "Tangent"];
        foreach (var (year, file) in Assemblies)
        {
            var vectors = Members(file, returnTypes: ["XYZ", "UV"]).Where(m => MemberReadPolicy.AllowsName(m.Name, m.IsMethod)).Select(m => m.Name).Distinct().ToList();
            var directions = vectors.Where(MemberDirection.Is).ToList();
            var missed = vectors.Except(directions).Except(reviewed).Where(n => sound.Any(n.Contains)).ToList();
            output.WriteLine($"{year}: {vectors.Count} names, directions: {string.Join(", ", directions.Order())}");

            Assert.Contains("FacingOrientation", directions);
            Assert.True(missed.Count == 0, $"Revit {year}: a direction or not? {string.Join(", ", missed)}");
            Assert.DoesNotContain(directions, n => Regex.IsMatch(n, "Origin|Position|Point|Center|Offset$|Location|Max|Min|End$|Start$"));
        }
    }

    [RevitApiFact]
    public void UnitNames_AreRealUnits_InEveryYear()
    {
        foreach (var (year, file) in Assemblies)
        {
            var units = Members(file, onlyType: "UnitTypeId").Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wrong = UnitNames.All.Concat(BareNumbers.Units).Where(n => !units.Contains(n)).ToList();
            Assert.True(wrong.Count == 0, $"Revit {year} has no unit {string.Join(", ", wrong)}");
        }
    }

    private static HashSet<string> EnumNames(string file, string type)
    {
        using var pe = new PEReader(File.OpenRead(file));
        var reader = pe.GetMetadataReader();
        return reader.TypeDefinitions.Select(reader.GetTypeDefinition).Where(t => reader.GetString(t.Name) == type).SelectMany(t => t.GetFields())
            .Select(f => reader.GetFieldDefinition(f)).Where(f => (f.Attributes & FieldAttributes.Literal) != 0).Select(f => reader.GetString(f.Name)).ToHashSet();
    }

    /// <summary>The words of a PascalCase name: "GetDeletePartFailureState" has Delete, "GetDeletedElementIds" has Deleted.</summary>
    private static IEnumerable<string> Words(string name) => Regex.Matches(name, "[A-Z]+(?![a-z])|[A-Z][a-z]*|[a-z]+|[0-9]+").Select(m => m.Value);

    /// <summary>
    /// Public members of the types of Autodesk.Revit.DB: properties with a getter and methods without arguments, on instances. With
    /// <paramref name="onlyType"/> the static ones of one type; with <paramref name="everyMethod"/> also methods that return nothing or take arguments;
    /// with <paramref name="returnTypes"/> only what returns one of these types of the API.
    /// </summary>
    private static List<(string Type, string Name, bool IsMethod)> Members(string file, bool everyMethod = false, string? onlyType = null, string[]? returnTypes = null)
    {
        using var pe = new PEReader(File.OpenRead(file));
        var reader = pe.GetMetadataReader();
        var members = new List<(string, string, bool)>();
        foreach (var type in reader.TypeDefinitions.Select(reader.GetTypeDefinition))
        {
            var typeName = reader.GetString(type.Name);
            if (!MemberReadPolicy.IsRevitDbNamespace(reader.GetString(type.Namespace)) || (type.Attributes & TypeAttributes.VisibilityMask) != TypeAttributes.Public ||
                (onlyType is not null && typeName != onlyType))
            {
                continue;
            }

            foreach (var method in type.GetMethods().Select(reader.GetMethodDefinition))
            {
                if ((method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public || (method.Attributes & MethodAttributes.Static) != 0 != onlyType is not null)
                {
                    continue;
                }

                var name = reader.GetString(method.Name);
                var signature = reader.GetBlobReader(method.Signature);
                var header = signature.ReadSignatureHeader();
                var arguments = header.IsGeneric ? -1 : signature.ReadCompressedInteger();
                var returns = arguments == 0 ? signature.ReadSignatureTypeCode() : SignatureTypeCode.Void;
                var returned = returnTypes is null || returns != SignatureTypeCode.TypeHandle ? returns.ToString()
                    : signature.ReadTypeHandle() is { Kind: HandleKind.TypeDefinition } handle ? reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)handle).Name) : string.Empty;
                if (returnTypes?.Contains(returned) == false)
                {
                    continue;
                }

                if ((method.Attributes & MethodAttributes.SpecialName) != 0)
                {
                    if (name.StartsWith("get_", StringComparison.Ordinal) && arguments == 0)
                    {
                        members.Add((typeName, name[4..], false));
                    }
                }
                else if (everyMethod || (arguments == 0 && returns != SignatureTypeCode.Void))
                {
                    members.Add((typeName, name, true));
                }
            }
        }

        return members;
    }

    /// <summary>Year → RevitAPI.dll of the package version that the Bridge compiles against.</summary>
    private static Dictionary<string, string> Find()
    {
        var found = new Dictionary<string, string>();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "RevitAgent.slnx")))
        {
            root = root.Parent;
        }

        var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } set
            ? set
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        packages = Path.Combine(packages, "nice3point.revit.api.revitapi");
        if (root is null || !Directory.Exists(packages))
        {
            return found;
        }

        var project = File.ReadAllText(Path.Combine(root.FullName, "src", "RevitAgent.Bridge", "RevitAgent.Bridge.csproj"));
        foreach (Match m in Regex.Matches(project, @"== '(?<year>\d{4})'""?>(?<version>[\d.]+)</RevitApiVersion>"))
        {
            var folder = Path.Combine(packages, m.Groups["version"].Value);
            if (Directory.Exists(folder) && Directory.GetFiles(folder, "RevitAPI.dll", SearchOption.AllDirectories).FirstOrDefault() is { } dll)
            {
                found[m.Groups["year"].Value] = dll;
            }
        }

        return found;
    }
}
