namespace AntecFluxProDisplay;

internal interface ITemperatureReader : IDisposable
{
    float? TryReadCelsius();
}

internal sealed class NullTemperatureReader : ITemperatureReader
{
    public static readonly NullTemperatureReader Instance = new();

    private NullTemperatureReader()
    {
    }

    public float? TryReadCelsius() => null;

    public void Dispose()
    {
    }
}
