namespace DotKernel.Tests.Integration.Infrastructure;

/// <summary>Patterns for the panic's backtrace lines: "  #n 0x&lt;address&gt; &lt;symbol&gt;+0x&lt;offset&gt;".</summary>
public static class Backtrace
{
    public static string Frame(string symbol) => $"  #[0-9]+ 0x[0-9a-f]{{16}} {symbol}\\+0x[0-9a-f]+";
}
