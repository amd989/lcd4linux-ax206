using System.Linq;
using ThemeEditor.Models;
using Xunit;

namespace ThemeEditor.Tests
{
    public class CoreLibraryTests
    {
        // ThemeEditor.Core is meant to run without a desktop UI (a web server or
        // a command-line tool), so it must not pull in Avalonia.
        [Fact]
        public void CoreDoesNotDependOnAvalonia()
        {
            var references = typeof(ConfigDocument).Assembly.GetReferencedAssemblies()
                .Select(a => a.Name ?? string.Empty);

            Assert.DoesNotContain(references, name => name.StartsWith("Avalonia"));
        }
    }
}
