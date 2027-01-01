using System;
using System.Threading;
using Avalonia.Automation;
using Xunit;

namespace ThemeEditor.Tests
{
    public class MainLoopTests
    {
        [Fact]
        public void KeepsRunningWhenADisabledControlIsPressed()
        {
            var runs = 0;
            Program.RunMainLoop(_ =>
            {
                runs++;
                if (runs < 3) throw new ElementNotEnabledException();
            }, CancellationToken.None);

            Assert.Equal(3, runs);
        }

        [Fact]
        public void StopsOnceTheAppQuits()
        {
            using var quit = new CancellationTokenSource();
            var runs = 0;
            Assert.Throws<ElementNotEnabledException>(() => Program.RunMainLoop(_ =>
            {
                runs++;
                quit.Cancel();
                throw new ElementNotEnabledException();
            }, quit.Token));

            Assert.Equal(1, runs);
        }

        [Fact]
        public void OtherErrorsStillEndTheApp()
        {
            var runs = 0;
            Assert.Throws<InvalidOperationException>(() => Program.RunMainLoop(_ =>
            {
                runs++;
                throw new InvalidOperationException();
            }, CancellationToken.None));

            Assert.Equal(1, runs);
        }
    }
}
