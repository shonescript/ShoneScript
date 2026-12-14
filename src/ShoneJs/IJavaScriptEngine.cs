namespace ShoneJs;

/// <summary>Runs a classic script in a persistent global scope without marshaling a result.</summary>
public interface IJavaScriptEngine
{
    void Execute(string documentName, string source);
}
