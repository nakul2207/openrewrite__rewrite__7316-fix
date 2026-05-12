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
using System.Text.RegularExpressions;
using OpenRewrite.Xml;

namespace OpenRewrite.CSharp.Recipes;

/// <summary>
/// Simple glob pattern matching for package names.
/// Supports * (matches any sequence of characters) and ? (matches single character).
/// </summary>
public static class GlobMatcher
{
    public static bool Matches(string value, string pattern)
    {
        if (string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase)) return true;
        if (!pattern.Contains('*') && !pattern.Contains('?'))
            return string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase);

        var regexPattern = "^" + Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        return Regex.IsMatch(value, regexPattern, RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// Gets the package reference name from a PackageReference tag, checking
    /// the Include attribute first, then falling back to the Update attribute.
    /// Some SDK-style .csproj files use &lt;PackageReference Update="..." /&gt;
    /// instead of Include for certain patterns.
    /// </summary>
    /// <returns>The package name, or null if neither attribute is present.</returns>
    public static string? GetPackageReferenceName(Tag tag)
    {
        var name = tag.GetAttributeValue("Include");
        if (name != null) return name;
        return tag.GetAttributeValue("Update");
    }
}
