using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    public class AppVersionTests
    {
        [Theory]
        [InlineData("0.15.2+3f9c2a1b8d7e6f5a4b3c2d1e0f9a8b7c6d5e4f3a", "Version 0.15.2 (3f9c2a1)")]
        [InlineData("0.15.2", "Version 0.15.2")]
        [InlineData("0.0.0-dev+dc120441bfb6572984195a7faee231e9cdad44ff", "Development build (dc12044)")]
        [InlineData("0.0.0-dev", "Development build")]
        [InlineData("1.0.0-rc.1+abc", "Version 1.0.0-rc.1 (abc)")]
        [InlineData("", "Unknown version")]
        [InlineData(null, "Unknown version")]
        public void DescribesTheBuild(string? informationalVersion, string expected) =>
            Assert.Equal(expected, AppVersion.Describe(informationalVersion));

        [Fact]
        public void ThisBuildHasAVersion() => Assert.NotEqual("Unknown version", AppVersion.Text);
    }
}
