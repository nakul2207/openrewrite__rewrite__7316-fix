/*
 * Copyright 2026 the original author or authors.
 * <p>
 * Licensed under the Moderne Source Available License (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 * <p>
 * https://docs.moderne.io/licensing/moderne-source-available-license
 * <p>
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
using OpenRewrite.Core;
using OpenRewrite.Xml;
using ExecutionContext = OpenRewrite.Core.ExecutionContext;

namespace OpenRewrite.CSharp.Recipes;

/// <summary>
/// Adds a NuGet PackageReference to .csproj files if not already present.
/// Supports Central Package Management (adds versionless ref + PackageVersion),
/// PrivateAssets/IncludeAssets/ExcludeAssets metadata, and VersionOverride.
/// </summary>
public class AddNuGetPackageReference : ScanningRecipe<DotNetBuildContext>
{
    public override string DisplayName => "Add NuGet package reference";

    public override string Description =>
        "Adds a `<PackageReference>` element to .csproj files if not already present. " +
        "Supports Central Package Management, PrivateAssets/IncludeAssets/ExcludeAssets, " +
        "and VersionOverride.";

    [Option(DisplayName = "Package name",
        Description = "The NuGet package name to add.",
        Example = "Newtonsoft.Json")]
    public string PackageName { get; set; } = "";

    [Option(DisplayName = "Version",
        Description = "The package version to add. If omitted and CPM is active, " +
                       "a versionless reference is added and the version comes from " +
                       "the central PackageVersion entry.",
        Example = "13.0.3",
        Required = false)]
    public string? Version { get; set; }

    [Option(DisplayName = "Version override",
        Description = "When Central Package Management is active, sets the " +
                       "VersionOverride attribute instead of Version.",
        Example = "13.0.3",
        Required = false)]
    public string? VersionOverride { get; set; }

    [Option(DisplayName = "Private assets",
        Description = "Sets the PrivateAssets metadata on the PackageReference.",
        Example = "all",
        Required = false)]
    public string? PrivateAssets { get; set; }

    [Option(DisplayName = "Include assets",
        Description = "Sets the IncludeAssets metadata on the PackageReference.",
        Example = "build;analyzers",
        Required = false)]
    public string? IncludeAssets { get; set; }

    [Option(DisplayName = "Exclude assets",
        Description = "Sets the ExcludeAssets metadata on the PackageReference.",
        Example = "runtime",
        Required = false)]
    public string? ExcludeAssets { get; set; }

    [Option(DisplayName = "Target framework",
        Description = "Optional TFM to scope the addition to (e.g., 'net8.0'). " +
                       "When set and the project has conditional ItemGroups per TFM, " +
                       "adds the reference to the matching conditional group.",
        Example = "net8.0",
        Required = false)]
    public string? TargetFramework { get; set; }

    public override DotNetBuildContext GetInitialValue(ExecutionContext ctx)
    {
        if (string.IsNullOrWhiteSpace(PackageName))
            throw new ArgumentException("PackageName must not be empty");
        return DotNetBuildContext.GetOrCreate(ctx);
    }

    public override ITreeVisitor<ExecutionContext> GetScanner(DotNetBuildContext acc) => new BuildContextScanner();

    public override ITreeVisitor<ExecutionContext> GetVisitor(DotNetBuildContext acc)
    {
        return Preconditions.Check(
            new IsProjectFile(),
            new AddNuGetVisitor(PackageName, Version, VersionOverride, PrivateAssets, IncludeAssets, ExcludeAssets, TargetFramework));
    }

    private class AddNuGetVisitor(
        string packageName,
        string? version,
        string? versionOverride,
        string? privateAssets,
        string? includeAssets,
        string? excludeAssets,
        string? targetFramework)
        : XmlVisitor<ExecutionContext>
    {
        private bool _alreadyPresent;
        private Tag? _lastUnconditionalItemGroup;
        private Tag? _lastConditionalItemGroup;

        private static string BuildAttribute(string name, string? value) =>
            value != null ? $" {name}=\"{value}\"" : "";

        public override Xml.Xml VisitDocument(Document document, ExecutionContext ctx)
        {
            _alreadyPresent = false;
            _lastUnconditionalItemGroup = null;
            _lastConditionalItemGroup = null;

            // Check if already present via marker
            var marker = document.Markers.FindFirst<MSBuildProject>();
            if (marker != null)
            {
                // Check PackageReferences
                foreach (var tfm in marker.TargetFrameworks)
                {
                    foreach (var pkgRef in tfm.PackageReferences)
                    {
                        if (GlobMatcher.Matches(pkgRef.Include, packageName))
                        {
                            _alreadyPresent = true;
                            break;
                        }
                    }
                    if (_alreadyPresent) break;
                }

                // Also check CentralPackageVersions (CPM)
                if (!_alreadyPresent && marker.ManagePackageVersionsCentrally)
                {
                    foreach (var cpv in marker.CentralPackageVersions)
                    {
                        if (GlobMatcher.Matches(cpv.Include, packageName))
                        {
                            _alreadyPresent = true;
                            break;
                        }
                    }
                }
            }

            if (_alreadyPresent)
                return document;

            var d = (Document)base.VisitDocument(document, ctx);

            if (_alreadyPresent)
                return d;

            // Determine whether CPM is active for this project
            var cpmActive = marker?.ManagePackageVersionsCentrally ?? false;

            // Choose which ItemGroup to use
            var targetItemGroup = _lastConditionalItemGroup ?? _lastUnconditionalItemGroup;

            // Build attributes string
            var versionAttr = "";
            if (versionOverride != null)
                versionAttr = BuildAttribute("VersionOverride", versionOverride);
            else if (version != null && (!cpmActive || versionOverride != null))
                versionAttr = BuildAttribute("Version", version);

            var privateAssetsAttr = BuildAttribute("PrivateAssets", privateAssets);
            var includeAssetsAttr = BuildAttribute("IncludeAssets", includeAssets);
            var excludeAssetsAttr = BuildAttribute("ExcludeAssets", excludeAssets);

            var tagContent = $"PackageReference Include=\"{packageName}\"{versionAttr}{privateAssetsAttr}{includeAssetsAttr}{excludeAssetsAttr}";

            // Build the new tag
            var tag = $"<{tagContent} />";
            var newRef = TagExtensions.BuildTag(tag);

            if (targetItemGroup != null)
            {
                DoAfterVisit(new AddToTagVisitor<ExecutionContext>(targetItemGroup, newRef));
            }
            else
            {
                var itemGroup = TagExtensions.BuildTag(
                    $"<ItemGroup>\n    {tag}\n  </ItemGroup>");
                DoAfterVisit(new AddToTagVisitor<ExecutionContext>(d.Root, itemGroup));
            }

            // If CPM is active and version is specified (but not VersionOverride),
            // also add a PackageVersion entry to the document
            if (cpmActive && version != null && versionOverride == null)
            {
                var pvTag = $"<PackageVersion Include=\"{packageName}\" Version=\"{version}\" />";
                var pvRef = TagExtensions.BuildTag(pvTag);

                // Find or create an ItemGroup for PackageVersion
                var pvItemGroup = FindOrCreatePackageVersionItemGroup(d);
                DoAfterVisit(new AddToTagVisitor<ExecutionContext>(pvItemGroup, pvRef));
            }

            DoAfterVisit(MSBuildProjectHelper.RegenerateMarkerVisitor());
            return d;
        }

        public override Xml.Xml VisitTag(Tag tag, ExecutionContext ctx)
        {
            var t = (Tag)base.VisitTag(tag, ctx);

            // Check XML directly for idempotency
            if (t.Name == "PackageReference")
            {
                var name = GlobMatcher.GetPackageReferenceName(t);
                if (name != null && GlobMatcher.Matches(name, packageName))
                    _alreadyPresent = true;
            }

            // Track ItemGroups for PackageReference placement
            if (t.Name == "ItemGroup")
            {
                var hasPackageRef = false;
                foreach (var child in t.GetChildren())
                {
                    if (child.Name == "PackageReference")
                    {
                        hasPackageRef = true;
                        break;
                    }
                }
                if (hasPackageRef)
                {
                    // Check if this is a conditional ItemGroup matching our target framework
                    var condition = t.GetAttributeValue("Condition");
                    if (targetFramework != null && condition != null &&
                        condition.Contains(targetFramework, StringComparison.OrdinalIgnoreCase))
                    {
                        _lastConditionalItemGroup = t;
                    }
                    else if (condition == null)
                    {
                        _lastUnconditionalItemGroup = t;
                    }
                }
                else
                {
                    // Also track ItemGroups with PackageVersion for CPM
                    foreach (var child in t.GetChildren())
                    {
                        if (child.Name == "PackageVersion")
                        {
                            hasPackageRef = true;
                            break;
                        }
                    }
                    if (!hasPackageRef && _lastUnconditionalItemGroup == null && t.GetAttributeValue("Condition") == null)
                        _lastUnconditionalItemGroup = t;
                }
            }

            return t;
        }

        /// <summary>
        /// Finds an existing ItemGroup with PackageVersion elements, or creates a new one.
        /// </summary>
        private static Tag FindOrCreatePackageVersionItemGroup(Document doc)
        {
            if (doc.Root.ContentList != null)
            {
                foreach (var content in doc.Root.ContentList)
                {
                    if (content is Tag child && child.Name == "ItemGroup" && child.ContentList != null)
                    {
                        foreach (var item in child.ContentList)
                        {
                            if (item is Tag itemTag && itemTag.Name == "PackageVersion")
                                return child;
                        }
                    }
                }
            }
            // Create new ItemGroup with a PackageVersion reference as template
            return TagExtensions.BuildTag("<ItemGroup>\n  </ItemGroup>");
        }
    }
}
