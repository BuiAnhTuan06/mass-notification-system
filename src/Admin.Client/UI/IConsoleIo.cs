namespace Admin.Client.UI;

/// <summary>
/// Trừu tượng hóa nhập/xuất Console phục vụ kiểm thử tự động các luồng điều khiển.
/// </summary>
public interface IConsoleIo
{
    void Write(string text);

    void WriteLine(string text = "");

    string? ReadLine();
}

public sealed class SystemConsoleIo : IConsoleIo
{
    public void Write(string text) => Console.Write(text);

    public void WriteLine(string text = "") => Console.WriteLine(text);

    public string? ReadLine() => Console.ReadLine();
}
