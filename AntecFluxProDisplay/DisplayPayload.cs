namespace AntecFluxProDisplay;

internal static class DisplayPayload
{
    public const int Length = 12;
    private const byte UnknownDigit = 0xEE;

    public static void Write(float? cpuCelsius, float? gpuCelsius, Span<byte> payload)
    {
        if (payload.Length < Length)
        {
            throw new ArgumentException($"Payload buffer must be at least {Length} bytes.", nameof(payload));
        }

        payload = payload[..Length];
        payload.Clear();

        payload[0] = 0x55;
        payload[1] = 0xAA;
        payload[2] = 0x01;
        payload[3] = 0x01;
        payload[4] = 0x06;

        EncodeTemperature(cpuCelsius, payload, 5);
        EncodeTemperature(gpuCelsius, payload, 8);

        byte checksum = 0;
        for (int i = 0; i < payload.Length - 1; i++)
        {
            unchecked
            {
                checksum += payload[i];
            }
        }

        payload[^1] = checksum;
    }

    private static void EncodeTemperature(float? celsius, Span<byte> payload, int offset)
    {
        if (celsius is not { } value || float.IsNaN(value) || float.IsInfinity(value))
        {
            payload[offset] = UnknownDigit;
            payload[offset + 1] = UnknownDigit;
            payload[offset + 2] = UnknownDigit;
            return;
        }

        value = Math.Clamp(value, 0.0f, 99.9f);
        int tenthsTotal = (int)(value * 10.0f);
        int whole = tenthsTotal / 10;

        payload[offset] = (byte)(whole / 10);
        payload[offset + 1] = (byte)(whole % 10);
        payload[offset + 2] = (byte)(tenthsTotal % 10);
    }
}
