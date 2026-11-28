namespace AntecFluxProDisplay;

internal static class DisplayPayload
{
    public const int Length = 12;
    private const byte UnknownDigit = 0xEE;

    public static void Write(Span<byte> payload, float? cpuCelsius, float? gpuCelsius)
    {
        if (payload.Length < Length)
        {
            throw new ArgumentException($"Payload buffer must be at least {Length} bytes.", nameof(payload));
        }

        payload[0] = 0x55;
        payload[1] = 0xAA;
        payload[2] = 0x01;
        payload[3] = 0x01;
        payload[4] = 0x06;

        EncodeTemperature(cpuCelsius, payload.Slice(5, 3));
        EncodeTemperature(gpuCelsius, payload.Slice(8, 3));

        byte checksum = 0;
        for (int i = 0; i < Length - 1; i++)
        {
            unchecked
            {
                checksum += payload[i];
            }
        }

        payload[Length - 1] = checksum;
    }

    private static void EncodeTemperature(float? celsius, Span<byte> destination)
    {
        if (celsius is not { } value || float.IsNaN(value) || float.IsInfinity(value))
        {
            destination[0] = UnknownDigit;
            destination[1] = UnknownDigit;
            destination[2] = UnknownDigit;
            return;
        }

        value = Math.Clamp(value, 0.0f, 99.9f);
        int tenthsTotal = (int)(value * 10.0f);
        int whole = Math.DivRem(tenthsTotal, 10, out int tenths);
        int tens = Math.DivRem(whole, 10, out int ones);

        destination[0] = (byte)tens;
        destination[1] = (byte)ones;
        destination[2] = (byte)tenths;
    }
}
