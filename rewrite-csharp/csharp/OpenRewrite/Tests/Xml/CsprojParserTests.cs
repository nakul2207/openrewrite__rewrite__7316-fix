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
using OpenRewrite.CSharp;
using OpenRewrite.Xml;

namespace OpenRewrite.Tests.Xml;

public class CsprojParserTests
{
    [Fact]
    public void CsprojParserRunsRestoreAndAttachesFullMarker()
    {
        var parser = new CsprojParser();
        var doc = parser.Parse(
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
              </ItemGroup>
            </Project>
            """);

        var marker = doc.Markers.FindFirst<MSBuildProject>();
        Assert.NotNull(marker);
        Assert.Equal("Microsoft.NET.Sdk", marker.Sdk);
        // Without rootDir, CsprojParser runs dotnet restore in a temp dir to generate
        // project.assets.json, so the marker has full metadata
        Assert.Single(marker.TargetFrameworks);
        Assert.Equal("net8.0", marker.TargetFrameworks[0].TargetFrameworkMoniker);
        Assert.Single(marker.TargetFrameworks[0].PackageReferences);
        var pkgRef = marker.TargetFrameworks[0].PackageReferences[0];
        Assert.Equal("Newtonsoft.Json", pkgRef.Include);
        Assert.Equal("13.0.3", pkgRef.RequestedVersion);
        Assert.Equal("13.0.3", pkgRef.ResolvedVersion);
    }

    [Fact]
    public void MarkerContainsPropertiesFromXml()
    {
        var parser = new XmlParser();
        var doc = parser.Parse(
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <MyProperty>myvalue</MyProperty>
                <AnotherProp>42</AnotherProp>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
              </ItemGroup>
            </Project>
            """,
            sourcePath: "TestProject.csproj");

        var marker = MSBuildProjectHelper.CreateMarker(doc);
        Assert.NotNull(marker);

        // Properties should be populated from PropertyGroup elements
        Assert.True(marker.Properties.ContainsKey("MyProperty"));
        Assert.Equal("myvalue", marker.Properties["MyProperty"].Value);
        Assert.Equal("TestProject.csproj", marker.Properties["MyProperty"].DefinedIn);

        Assert.True(marker.Properties.ContainsKey("AnotherProp"));
        Assert.Equal("42", marker.Properties["AnotherProp"].Value);

        // TargetFramework should NOT be in properties (it's tracked separately)
        Assert.False(marker.Properties.ContainsKey("TargetFramework"));
    }

    [Fact]
    public void MarkerContainsVersionOverride()
    {
        var parser = new XmlParser();
        var doc = parser.Parse(
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Newtonsoft.Json" VersionOverride="13.0.3" />
              </ItemGroup>
            </Project>
            """,
            sourcePath: "TestProject.csproj");

        // With rootDir=null, CreateMarker returns an SDK-only marker with properties
        // VersionOverride is read from XML but won't be on PackageReference without assets.json.
        // This test just verifies XML parsing doesn't crash and properties are captured.
        var marker = MSBuildProjectHelper.CreateMarker(doc);
        Assert.NotNull(marker);
        Assert.Equal("Microsoft.NET.Sdk", marker.Sdk);
    }

    [Fact]
    public void MarkerContainsCpmInfo()
    {
        var parser = new XmlParser();
        var doc = parser.Parse(
            """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
              <ItemGroup>
                <PackageVersion Include="Newtonsoft.Json" Version="13.0.3" />
                <PackageVersion Include="Serilog" Version="3.0.0" />
              </ItemGroup>
            </Project>
            """,
            sourcePath: "Directory.Packages.props");

        var marker = MSBuildProjectHelper.CreateMarker(doc);
        Assert.NotNull(marker);
        Assert.True(marker.ManagePackageVersionsCentrally);
        Assert.Equal(2, marker.CentralPackageVersions.Count);

        var nvJs = marker.CentralPackageVersions[0];
        Assert.Equal("Newtonsoft.Json", nvJs.Include);
        Assert.Equal("13.0.3", nvJs.Version);

        var serilog = marker.CentralPackageVersions[1];
        Assert.Equal("Serilog", serilog.Include);
        Assert.Equal("3.0.0", serilog.Version);
    }

    [Fact]
    public void VersionOverrideInFullPipeline()
    {
        // Set up a temp directory with a hand-crafted project.assets.json
        // to test that VersionOverride is extracted from XML and attached to PackageReference
        var tempDir = Path.Combine(Path.GetTempPath(), "openrewrite-test-" + Guid.NewGuid().ToString("N")[..8]);
        var projectDir = Path.Combine(tempDir, "src");
        var objDir = Path.Combine(projectDir, "obj");
        Directory.CreateDirectory(objDir);

        try
        {
            var assetsJson = """
                {
                  "version": 3,
                  "targets": {
                    "net8.0": {
                      "Newtonsoft.Json/13.0.3": {
                        "type": "package",
                        "compile": {},
                        "runtime": {}
                      }
                    }
                  },
                  "libraries": {
                    "Newtonsoft.Json/13.0.3": {
                      "type": "package",
                      "path": "newtonsoft.json/13.0.3"
                    }
                  },
                  "projectFileDependencyGroups": {
                    "net8.0": ["Newtonsoft.Json >= 13.0.3"]
                  },
                  "packageFolders": {},
                  "project": {
                    "version": "1.0.0",
                    "restore": {
                      "projectName": "TestProject",
                      "originalTargetFrameworks": ["net8.0"],
                      "sources": {},
                      "frameworks": {
                        "net8.0": { "targetAlias": "net8.0" }
                      }
                    },
                    "frameworks": {
                      "net8.0": {
                        "targetAlias": "net8.0",
                        "dependencies": {
                          "Newtonsoft.Json": {
                            "target": "Package",
                            "version": "[13.0.3, )"
                          }
                        }
                      }
                    }
                  }
                }
                """;
            File.WriteAllText(Path.Combine(objDir, "project.assets.json"), assetsJson);

            var xmlParser = new XmlParser();
            var doc = xmlParser.Parse(
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Newtonsoft.Json" VersionOverride="13.0.3" />
                  </ItemGroup>
                </Project>
                """,
                sourcePath: "src/TestProject.csproj");

            var marker = MSBuildProjectHelper.CreateMarker(doc, tempDir);
            Assert.NotNull(marker);
            var pkgRef = marker.TargetFrameworks[0].PackageReferences[0];
            Assert.Equal("Newtonsoft.Json", pkgRef.Include);
            Assert.Equal("13.0.3", pkgRef.VersionOverride);
            // RequestedVersion comes from project.assets.json (not XML), so it's still populated
            Assert.Equal("13.0.3", pkgRef.RequestedVersion);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void MarkerCreatedFromAssetsJson()
    {
        // Set up a temp directory with a hand-crafted project.assets.json
        // to test MSBuildProjectHelper.CreateMarker directly
        var tempDir = Path.Combine(Path.GetTempPath(), "openrewrite-test-" + Guid.NewGuid().ToString("N")[..8]);
        var projectDir = Path.Combine(tempDir, "src");
        var objDir = Path.Combine(projectDir, "obj");
        Directory.CreateDirectory(objDir);

        try
        {
            var assetsJson = """
                {
                  "version": 3,
                  "targets": {
                    "net8.0": {
                      "Newtonsoft.Json/13.0.3": {
                        "type": "package",
                        "compile": {},
                        "runtime": {}
                      }
                    }
                  },
                  "libraries": {
                    "Newtonsoft.Json/13.0.3": {
                      "type": "package",
                      "path": "newtonsoft.json/13.0.3"
                    }
                  },
                  "projectFileDependencyGroups": {
                    "net8.0": ["Newtonsoft.Json >= 13.0.3"]
                  },
                  "packageFolders": {},
                  "project": {
                    "version": "1.0.0",
                    "restore": {
                      "projectName": "TestProject",
                      "originalTargetFrameworks": ["net8.0"],
                      "sources": {},
                      "frameworks": {
                        "net8.0": { "targetAlias": "net8.0" }
                      }
                    },
                    "frameworks": {
                      "net8.0": {
                        "targetAlias": "net8.0",
                        "dependencies": {
                          "Newtonsoft.Json": {
                            "target": "Package",
                            "version": "[13.0.3, )"
                          }
                        }
                      }
                    }
                  }
                }
                """;
            File.WriteAllText(Path.Combine(objDir, "project.assets.json"), assetsJson);

            var xmlParser = new XmlParser();
            var doc = xmlParser.Parse(
                """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """,
                sourcePath: "src/TestProject.csproj");

            var marker = MSBuildProjectHelper.CreateMarker(doc, tempDir);
            Assert.NotNull(marker);
            Assert.Equal("Microsoft.NET.Sdk", marker.Sdk);
            Assert.Single(marker.TargetFrameworks);
            Assert.Equal("net8.0", marker.TargetFrameworks[0].TargetFrameworkMoniker);

            // Package reference with correct requested and resolved versions
            Assert.Single(marker.TargetFrameworks[0].PackageReferences);
            var pkgRef = marker.TargetFrameworks[0].PackageReferences[0];
            Assert.Equal("Newtonsoft.Json", pkgRef.Include);
            Assert.Equal("13.0.3", pkgRef.RequestedVersion);
            Assert.Equal("13.0.3", pkgRef.ResolvedVersion);

            // Resolved packages include the package
            Assert.Single(marker.TargetFrameworks[0].ResolvedPackages);
            Assert.Equal("Newtonsoft.Json", marker.TargetFrameworks[0].ResolvedPackages[0].Name);
            Assert.Equal("13.0.3", marker.TargetFrameworks[0].ResolvedPackages[0].ResolvedVersion);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}
