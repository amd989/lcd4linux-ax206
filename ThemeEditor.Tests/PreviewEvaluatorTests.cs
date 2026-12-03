using System;
using System.Collections.Generic;
using ThemeEditor.Rendering;
using Xunit;

namespace ThemeEditor.Tests
{
    public class PreviewEvaluatorTests
    {
        private static PreviewEvaluator Eval(double sample = 65, Dictionary<string, string>? vars = null) =>
            new(name => vars != null && vars.TryGetValue(name, out var v) ? v : null, sample, new DateTime(2026, 1, 2, 16, 5, 9));

        [Theory]
        [InlineData("'CPU'", "CPU")]
        [InlineData("1 + 2 * 3", "7")]
        [InlineData("10 / 4", "2.5")]
        [InlineData("'a' . 'b' . 3", "ab3")]
        [InlineData("precision(3.14159, 2)", "3.14")]
        [InlineData("1 > 2 ? 'yes' : 'no'", "no")]
        [InlineData("'abc' eq 'abc'", "1")]
        [InlineData("strftime('%H:%M', time())", "16:05")]
        [InlineData("\"'quoted'\"", "quoted")]
        [InlineData("7 % 3", "1")]
        [InlineData("7.5 % 2", "1.5")]
        [InlineData("-7 % 3", "-1")]
        [InlineData("5 % 0.5", "0")]
        [InlineData("5 % 0", "0")]
        public void EvaluatesPureExpressions(string expression, string expected) =>
            Assert.Equal(expected, Eval().Evaluate(expression).AsString());

        [Theory]
        [InlineData("precision(exec('cat /sys/class/thermal/thermal_zone4/temp', 10000) / 1000, 0).'°C'", "65°C")]
        [InlineData("precision(proc_stat::cpu('busy', 500), 0).'%'", "65%")]
        [InlineData("precision(netdev('eno1', 'Rx_bytes', 500) / 1048576, 1).' M/S'", "65.0 M/S")]
        public void LiveReadingsPreviewAsTheSampleLevel(string expression, string expected) =>
            Assert.Equal(expected, Eval().Evaluate(expression).AsString());

        [Fact]
        public void ResolvesVariablesSection()
        {
            var vars = new Dictionary<string, string> { ["eth_if"] = "'eth0'", ["tick"] = "500" };
            Assert.Equal("eth0", Eval(vars: vars).Evaluate("eth_if").AsString());
            Assert.Equal(500, Eval(vars: vars).Evaluate("tick").AsNumber());
        }

        [Fact]
        public void BrokenExpressionsDoNotThrow() =>
            Assert.Equal(string.Empty, Eval().Evaluate("precision(1, ").AsString());
    }

    public class LcdColorTests
    {
        [Theory]
        [InlineData("'ffffff'", 255)]
        [InlineData("'ffffff00'", 255)]  // GD alpha 0 is opaque
        [InlineData("'ffffffff'", 0)]    // GD alpha 127 is transparent
        [InlineData("'ffffff80'", 127)]
        public void WidgetColorsUseGdAlpha(string value, byte alpha) =>
            Assert.Equal(alpha, ThemeEditor.Rendering.LcdColor.ParseWidgetColor(value).Alpha);

        [Fact]
        public void OpaqueColorsAreWrittenInShortForm()
        {
            Assert.Equal("0078ff", ThemeEditor.Rendering.LcdColor.FormatWidgetColor(0x00, 0x78, 0xff, 255));
            Assert.Equal("0078ff7f", ThemeEditor.Rendering.LcdColor.FormatWidgetColor(0x00, 0x78, 0xff, 128));
        }
    }
}
