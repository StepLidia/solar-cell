using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SolarProfitabilityEstimator.Application.Interfaces;
using SolarProfitabilityEstimator.Application.Models;
using SolarProfitabilityEstimator.Application.Optimization;

namespace SolarProfitabilityEstimator.Application.Services;

/// <summary>
/// Provides functionality to calculate the profitability of a solar panel installation based on input parameters such as system size, annual yield, electricity price, installation cost, and self-consumption rate.
/// </summary>
public sealed class SolarProfitabilityCalculator : ISolarProfitabilityCalculator
{
    /// <summary>
    /// Repository to access solar-related data, if needed for future enhancements or calculations.
    /// </summary>
    private readonly ISolarRepository solarRepository;

    /// <summary>
    /// Logger to log intermediate information in calculations.
    /// </summary>
    private readonly ILogger<SolarProfitabilityCalculator> logger;

    public SolarProfitabilityCalculator(ISolarRepository solarRepository, ILogger<SolarProfitabilityCalculator> logger)
    {
        this.solarRepository = solarRepository;
        this.logger = logger;
    }

    /// <inheritdoc />
    public async Task<SolarEstimateResponse> CalculateAsync(SolarEstimateRequest request)
    {
        if (request.SystemSizeKw <= 0)
        {
            throw new ArgumentException("System size must be greater than zero.");
        }

        if (request.AnnualYieldPerKw <= 0)
        {
            throw new ArgumentException("Annual yield must be greater than zero.");
        }

        if (request.ElectricityPricePerKwh <= 0)
        {
            throw new ArgumentException("Electricity price must be greater than zero.");
        }

        if (request.InstallationCost <= 0)
        {
            throw new ArgumentException("Installation cost must be greater than zero.");
        }

        if (request.SelfConsumptionRate < 0 || request.SelfConsumptionRate > 1)
        {
            throw new ArgumentException("Self-consumption rate must be between 0 and 1.");
        }

        var stopwatch = Stopwatch.StartNew();

        decimal annualProductionKwh = request.SystemSizeKw * request.AnnualYieldPerKw;
        decimal annualSavings = annualProductionKwh * request.SelfConsumptionRate * request.ElectricityPricePerKwh;
        decimal paybackYears = annualSavings > 0 ? request.InstallationCost / annualSavings : 0;

        stopwatch.Stop();

        this.logger.LogInformation("Calculated solar profitability for {SystemSize}kW in {ElapsedMs}ms.", request.SystemSizeKw, stopwatch.ElapsedMilliseconds);

        var result = new SolarEstimateResponse
        {
            AnnualProductionKwh = Math.Round(annualProductionKwh, 2),
            AnnualSavings = Math.Round(annualSavings, 2),
            PaybackYears = Math.Round(paybackYears, 2),
        };

        var dbEntry = new Domain.Entities.SolarEstimate
        {
            Id = Guid.NewGuid(),
            TrackingId = request.ClientId,
            SystemSizeKw = request.SystemSizeKw,
            AnnualProductionKwh = result.AnnualProductionKwh,
            AnnualSavings = result.AnnualSavings,
        };

        await this.solarRepository.SaveEstimateAsync(dbEntry);

        this.logger.LogInformation("Saved solar estimate with client ID {ClientId}.", request.ClientId);

        return result;
    }

    /// <inheritdoc />
    public SolarOptimizationResult OptimizeSolarPanelOrientation(SolarOptimizationInput input)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Estimates electrical energy in kWh using irradiance in W/m² and efficiency as a fraction.
    /// Tilt is measured from horizontal; azimuth is clockwise from north (180° is south).
    /// Each weather sample applies until the next timestamp; the last sample ends the period.
    /// Timestamps without a DateTime kind are interpreted as UTC.
    /// </summary>
    private static double CalculateTotalEnergy(SolarOptimizationInput input, double tiltAngle, double azimuthAngle)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Weather);

        if (!double.IsFinite(input.Latitude) || input.Latitude < -90 || input.Latitude > 90 ||
            !double.IsFinite(input.Longitude) || input.Longitude < -180 || input.Longitude > 180)
        {
            throw new ArgumentException("Latitude must be between -90 and 90 and longitude between -180 and 180.", nameof(input));
        }

        if (!double.IsFinite(input.PanelAreaM2) || input.PanelAreaM2 <= 0 ||
            !double.IsFinite(input.PanelEfficiency) || input.PanelEfficiency < 0 || input.PanelEfficiency > 1)
        {
            throw new ArgumentException("Panel area must be positive and efficiency must be between 0 and 1.", nameof(input));
        }

        if (!double.IsFinite(tiltAngle) || tiltAngle < 0 || tiltAngle > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(tiltAngle), "Tilt must be between 0 and 90 degrees.");
        }

        if (!double.IsFinite(azimuthAngle))
        {
            throw new ArgumentOutOfRangeException(nameof(azimuthAngle), "Azimuth must be finite.");
        }

        if (input.Weather.Count < 2)
        {
            throw new ArgumentException("At least two weather samples are required to calculate total energy.");
        }

        double totalEnergyKWh = 0;
        double tiltCosine = Math.Cos(double.DegreesToRadians(tiltAngle));

        for (int i = 0; i < input.Weather.Count - 1; i++)
        {
            var sample = input.Weather[i];
            var nextSample = input.Weather[i + 1];

            var timestamp = ToUtc(sample.Timestamp);
            var timeDifferenceHours = (ToUtc(nextSample.Timestamp) - timestamp).TotalHours;

            if (timeDifferenceHours <= 0)
            {
                throw new ArgumentException("Weather samples must be in a chronological order and have a positive time difference.");
            }

            var (sunAltitude, sunAzimuth) = CalculateSunPosition(input.Latitude, input.Longitude, timestamp);

            if (sunAltitude <= 0)
            {
                continue; // sun is below the horizon
            }

            var incidenceCosine = CalculateIncidenceCosine(tiltAngle, azimuthAngle % 360, sunAltitude, sunAzimuth);

            var directIrradiance = sample.DirectNormalIrradiance * incidenceCosine;
            var diffuseIrradiance = sample.DiffuseHorizontalIrradiance * (1 + tiltCosine) / 2;
            var reflectedIrradiance = sample.GlobalHorizontalIrradiance * 0.2 * (1 - tiltCosine) / 2; // assuming 20% ground reflectivity

            var panelIrradiance = Math.Max(0, directIrradiance + diffuseIrradiance + reflectedIrradiance);
            totalEnergyKWh += panelIrradiance * input.PanelAreaM2 * input.PanelEfficiency * timeDifferenceHours / 1000;
        }

        return totalEnergyKWh;
    }

    private static DateTime ToUtc(DateTime timestamp)
    {
        return timestamp.Kind == DateTimeKind.Local
            ? timestamp.ToUniversalTime()
            : DateTime.SpecifyKind(timestamp, DateTimeKind.Utc);
    }

    private static (double Altitude, double Azimuth) CalculateSunPosition(double latitude, double longitude, DateTime timestampUtc)
    {
        // NOAA approximation: https://gml.noaa.gov/grad/solcalc/solareqns.PDF
        double daysInYear = DateTime.IsLeapYear(timestampUtc.Year) ? 366 : 365;
        double fractionalYear = 2 * Math.PI / daysInYear *
            (timestampUtc.DayOfYear - 1 + ((timestampUtc.TimeOfDay.TotalHours - 12) / 24));
        double equationOfTime = 229.18 * (0.000075 + (0.001868 * Math.Cos(fractionalYear)) -
            (0.032077 * Math.Sin(fractionalYear)) - (0.014615 * Math.Cos(2 * fractionalYear)) -
            (0.040849 * Math.Sin(2 * fractionalYear)));
        double declination = 0.006918 - (0.399912 * Math.Cos(fractionalYear)) +
            (0.070257 * Math.Sin(fractionalYear)) - (0.006758 * Math.Cos(2 * fractionalYear)) +
            (0.000907 * Math.Sin(2 * fractionalYear)) - (0.002697 * Math.Cos(3 * fractionalYear)) +
            (0.00148 * Math.Sin(3 * fractionalYear));

        double solarTimeMinutes = (((timestampUtc.TimeOfDay.TotalMinutes + equationOfTime + (4 * longitude)) % 1440) + 1440) % 1440;
        double hourAngle = double.DegreesToRadians((solarTimeMinutes / 4) - 180);
        double latitudeRad = double.DegreesToRadians(latitude);
        double altitudeSine =
            (Math.Sin(latitudeRad) * Math.Sin(declination)) +
            (Math.Cos(latitudeRad) * Math.Cos(declination) * Math.Cos(hourAngle));
        double altitude = Math.Asin(Math.Clamp(altitudeSine, -1, 1));
        double azimuth = Math.Atan2(
            Math.Sin(hourAngle),
            (Math.Cos(hourAngle) * Math.Sin(latitudeRad)) - (Math.Tan(declination) * Math.Cos(latitudeRad)));

        return (double.RadiansToDegrees(altitude), (double.RadiansToDegrees(azimuth) + 180 + 360) % 360);
    }

    private static double CalculateIncidenceCosine(double panelTiltAngle, double panelAzimuthAngle, double sunAltitudeAngle, double sunAzimuthAngle)
    {
        // Convert angles from degrees to radians
        double tiltRad = double.DegreesToRadians(panelTiltAngle);
        double azimuthRad = double.DegreesToRadians(panelAzimuthAngle);
        double sunAltitudeRad = double.DegreesToRadians(sunAltitudeAngle);
        double sunAzimuthRad = double.DegreesToRadians(sunAzimuthAngle);

        // Calculate the cosine of the incidence angle
        double cosIncidence = (Math.Sin(sunAltitudeRad) * Math.Cos(tiltRad)) +
                              (Math.Cos(sunAltitudeRad) * Math.Sin(tiltRad) * Math.Cos(sunAzimuthRad - azimuthRad));

        return Math.Max(0, cosIncidence);
    }
}
