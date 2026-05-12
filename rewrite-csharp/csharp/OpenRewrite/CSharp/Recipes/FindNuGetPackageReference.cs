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
/// Searches for .csproj files that reference a specific NuGet package.
/// Supports glob patterns, version filtering, Central Package Management,
/// and raw XML fallback when the marker is absent.
/// </summary>
public class FindNuGetPackageReference : Recipe
{
    public override string DisplayName => "Find NuGet package reference";

    public override string Description =>
        "Searches for .csproj files that reference a specific NuGet package. " +
        "Supports glob patterns, version filtering, and Central Package Management. " +
        "Falls back to raw XML scanning when the MSBuildProject marker is absent. " +
        "Intended for use as a precondition to scope other recipes.";

    [Option(DisplayName = "Package name",
        Description = "The NuGet package name to search for. Supports glob patterns.",
        Example = "Swashbuckle.AspNetCore")]
    public string PackageName { get; set; } = "";

    [Option(DisplayName = "Version",
        Description = "Optional version pattern to filter by. Supports glob patterns. " +
                       "If omitted, any version matches.",
        Example = "13.*",
        Required = false)]
    public string? Version { get; set; }

    public override ITreeVisitor<ExecutionContext> GetVisitor()
    {
        return Preconditions.Check(
            new IsProjectFile(),
            new FindNuGetPackageReferenceVisitor(PackageName, Version));
    }

    private class FindNuGetPackageReferenceVisitor(string packageName, string? version)
        : XmlVisitor<ExecutionContext>
    {
        private static bool MatchesVersion(string? actualVersion, string? pattern)
        {
            if (pattern == null) return true;
            if (actualVersion == null) return false;
            return GlobMatcher.Matches(actualVersion, pattern);
        }

        public override Xml.Xml VisitDocument(Document document, ExecutionContext ctx)
        {
            // Check marker first (has resolved versions)
            var marker = document.Markers.FindFirst<MSBuildProject>();
            if (marker != null)
            {
                // Check PackageReferences per TFM
                foreach (var tfm in marker.TargetFrameworks)
                {
                    foreach (var pkgRef in tfm.PackageReferences)
                    {
                        if (GlobMatcher.Matches(pkgRef.Include, packageName) &&
                            MatchesVersion(pkgRef.ResolvedVersion ?? pkgRef.RequestedVersion, version))
                        {
                            return document.WithMarkers(
                                document.Markers.Add(new SearchResult(Guid.NewGuid(), null)));
                        }
                    }
                }

                // Check CentralPackageVersions (CPM)
                if (marker.ManagePackageVersionsCentrally)
                {
                    foreach (var cpv in marker.CentralPackageVersions)
                    {
                        if (GlobMatcher.Matches(cpv.Include, packageName) &&
                            MatchesVersion(cpv.Version, version))
                        {
                            return document.WithMarkers(
                                document.Markers.Add(new SearchResult(Guid.NewGuid(), null)));
                        }
                    }
                }
            }

            // Fallback: scan raw XML for PackageReference/PackageVersion elements
            // even when marker is absent or didn't have the package
            if (document.Root.ContentList != null)
            {
                foreach (var content in document.Root.ContentList)
                {
                    if (content is not Tag child || child.Name != "ItemGroup" || child.ContentList == null)
                        continue;

                    foreach (var item in child.ContentList)
                    {
                        if (item is not Tag itemTag) continue;

                        if (itemTag.Name == "PackageReference")
                        {
                            var name = GlobMatcher.GetPackageReferenceName(itemTag);
                            var ver = itemTag.GetAttributeValue("Version") ?? itemTag.GetChild("Version")?.GetValue();
                            if (name != null && GlobMatcher.Matches(name, packageName) &&
                                MatchesVersion(ver, version))
                            {
                                return document.WithMarkers(
                                    document.Markers.Add(new SearchResult(Guid.NewGuid(), null)));
                            }
                        }

                        if (itemTag.Name == "PackageVersion" && version == null)
                        {
                            var name = itemTag.GetAttributeValue("Include");
                            if (name != null && GlobMatcher.Matches(name, packageName))
                            {
                                return document.WithMarkers(
                                    document.Markers.Add(new SearchResult(Guid.NewGuid(), null)));
                            }
                        }
                    }
                }
            }

            return document;
        }
    }
}
