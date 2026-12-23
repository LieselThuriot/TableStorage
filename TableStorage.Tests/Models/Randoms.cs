namespace TableStorage.Tests.Models;

public static class Randoms
{
    public static string String() => Guid.NewGuid().ToString("N");
    public static string From(string value, string value2) => value + String() + value2;
}