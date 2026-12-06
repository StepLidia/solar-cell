using System.Reflection;
using SolarProfitabilityEstimator.Application.Optimization;
using SolarProfitabilityEstimator.Application.Services;

namespace SolarProfitabilityEstimator.Tests;

public sealed class SolarEnergyTests
{
    [Theory]
    [InlineData(0, 0.12)]
    [InlineData(60, 0.126)]
    public void CalculateTotalEnergy_IntegratesUnequalIntervalsWithAreaEfficiencyAndTilt(double tilt, double expected)
    {
        var timestamp = new DateTime(2026, 3, 20, 10, 0, 0, DateTimeKind.Utc);
        var weather = new WeatherSample[]
        {
            new WeatherSample(timestamp, 0, 100, 600, 25),
            new WeatherSample(timestamp.AddHours(1), 0, 100, 600, 25),
            new WeatherSample(timestamp.AddHours(3), 0, 0, 0, 25),
        };
        var input = new SolarOptimizationInput(0, 0, 2, 0.2, weather);

        Assert.Equal(expected, CalculateEnergy(input, tilt, 180), 10);
    }

    [Fact]
    public void CalculateTotalEnergy_MorningSunProducesMoreEnergyForEastFacingPanel()
    {
        var input = CreateDirectInput(new DateTime(2026, 3, 20, 8, 0, 0, DateTimeKind.Utc));

        Assert.True(CalculateEnergy(input, 60, 90) > 0);
        Assert.Equal(0, CalculateEnergy(input, 60, 270), 10);
        Assert.Equal(CalculateEnergy(input, 60, 90), CalculateEnergy(input, 60, 450), 10);
    }

    [Fact]
    public void CalculateTotalEnergy_UsesLongitudeToDetermineDaylight()
    {
        var input = CreateDirectInput(new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc));

        Assert.InRange(CalculateEnergy(input, 0, 0), 0.39, 0.4);
        Assert.Equal(0, CalculateEnergy(input with { Longitude = 180 }, 0, 0));
    }

    [Fact]
    public void CalculateTotalEnergy_NorthernWinterSunFavorsSouthFacingPanel()
    {
        var input = CreateDirectInput(new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc)) with { Latitude = 47 };

        Assert.True(CalculateEnergy(input, 60, 180) > CalculateEnergy(input, 0, 0));
        Assert.Equal(0, CalculateEnergy(input, 60, 0), 10);
    }

    [Fact]
    public void CalculateTotalEnergy_ZeroEfficiencyProducesNoEnergy()
    {
        var input = CreateDirectInput(new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc));

        Assert.Equal(0, CalculateEnergy(input with { PanelEfficiency = 0 }, 0, 0));
    }

    [Fact]
    public void CalculateTotalEnergy_UnspecifiedTimestampIsInterpretedAsUtc()
    {
        var timestamp = new DateTime(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc);

        Assert.Equal(
            CalculateEnergy(CreateDirectInput(timestamp), 30, 180),
            CalculateEnergy(CreateDirectInput(DateTime.SpecifyKind(timestamp, DateTimeKind.Unspecified)), 30, 180));
    }

    [Fact]
    public void CalculateTotalEnergy_RejectsInsufficientSamples()
    {
        var input = new SolarOptimizationInput(0, 0, 2, 0.2, []);

        var exception = Assert.Throws<TargetInvocationException>(() => CalculateEnergy(input, 0, 0));
        Assert.IsType<ArgumentException>(exception.InnerException);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CalculateTotalEnergy_RejectsNonIncreasingTimestampsEvenAtNight(int hours)
    {
        var timestamp = new DateTime(2026, 3, 20, 0, 0, 0, DateTimeKind.Utc);
        var weather = new WeatherSample[]
        {
            new WeatherSample(timestamp, 0, 0, 0, 25),
            new WeatherSample(timestamp.AddHours(hours), 0, 0, 0, 25),
        };
        var input = new SolarOptimizationInput(0, 0, 2, 0.2, weather);

        var exception = Assert.Throws<TargetInvocationException>(() => CalculateEnergy(input, 0, 0));
        Assert.IsType<ArgumentException>(exception.InnerException);
    }

    private static SolarOptimizationInput CreateDirectInput(DateTime timestamp)
    {
        var weather = new WeatherSample[]
        {
            new WeatherSample(timestamp, 1000, 0, 0, 25),
            new WeatherSample(timestamp.AddHours(1), 1000, 0, 0, 25),
        };
        return new SolarOptimizationInput(0, 0, 2, 0.2, weather);
    }

    private static double CalculateEnergy(SolarOptimizationInput input, double tilt, double azimuth)
    {
        // Keep the existing private API while testing the calculation independently of the unfinished optimizer.
        var method = typeof(SolarProfitabilityCalculator).GetMethod("CalculateTotalEnergy", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (double)method.Invoke(null, [input, tilt, azimuth])!;
    }
}
