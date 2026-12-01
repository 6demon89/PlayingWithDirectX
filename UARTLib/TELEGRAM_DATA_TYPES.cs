// ============================================================================
// File: TELEGRAM_DATA_TYPES.cs
// Role in UART / EnOcean Hardware Layer:
//   Lists every standard physical or logical sensor/actuator measurement kind
//   recognized across EnOcean EEP decoders and telemetry charts (buttons,
//   temperature, humidity, CO2, power meters, HVAC valves, alarms, etc.).
//   Think of it as the shared "dictionary of labels" so decoders and UI charts
//   always agree on what a number means.
//
// C# Keywords Used Here:
//   - "public enum": Defines a fixed, named set of integer constants so code
//     uses descriptive names like Temperature instead of magic numbers.
// ============================================================================

namespace UARTLib;

/// <summary>
/// Normalized physical and logical measurement categories used across EnOcean EEP decoders and telemetry charts.
/// </summary>
/// <remarks>
/// Paired with numeric values in <see cref="TelegramTypeData"/> to represent decoded telegram outputs uniformly.
/// </remarks>
public enum TELEGRAM_DATA_TYPES
{
    // Switches & Inputs
    /// <summary>Switch or pushbutton pressed.</summary>
    ButtonPress,
    /// <summary>Switch or pushbutton released.</summary>
    ButtonRelease,
    /// <summary>Rocker switch state change.</summary>
    RockerSwitch,
    /// <summary>Door/window magnetic contact opened.</summary>
    ContactOpen,
    /// <summary>Door/window magnetic contact closed.</summary>
    ContactClosed,
    /// <summary>Hotel/room key card inserted into holder.</summary>
    KeyCardInserted,
    /// <summary>Hotel/room key card removed from holder.</summary>
    KeyCardRemoved,

    // Environmental Sensors
    /// <summary>Ambient or surface temperature (°C).</summary>
    Temperature,
    /// <summary>Relative humidity (% r.h.).</summary>
    Humidity,
    /// <summary>Ambient light level (lux).</summary>
    IlluminationLux,
    /// <summary>Room/zone occupancy presence state (1 = occupied, 0 = unoccupied).</summary>
    Occupancy,
    /// <summary>Motion detection trigger.</summary>
    Motion,
    /// <summary>Carbon dioxide concentration (ppm).</summary>
    CO2,
    /// <summary>Volatile organic compounds concentration.</summary>
    VOC,
    /// <summary>Barometric air pressure.</summary>
    Barometer,
    /// <summary>Ambient acoustic sound level.</summary>
    SoundLevel,
    /// <summary>Mechanical vibration / shock level.</summary>
    Vibration,

    // Energy & Power
    /// <summary>Battery charge or health level.</summary>
    BatteryStatus,
    /// <summary>Cumulative electrical energy consumption (kWh).</summary>
    EnergyConsumption,
    /// <summary>Instantaneous electrical power (W).</summary>
    PowerMeter,
    /// <summary>Electrical current (A).</summary>
    Current,
    /// <summary>Electrical supply voltage (V).</summary>
    Voltage,

    // Actuators
    /// <summary>On/off or percentage switch output level.</summary>
    SwitchLevel,
    /// <summary>Dimming level percentage.</summary>
    DimmerLevel,
    /// <summary>Motorized blind or shutter position.</summary>
    MotorControl,
    /// <summary>HVAC radiator/pipe valve opening percentage.</summary>
    ValvePosition,
    /// <summary>Target HVAC temperature or percentage setpoint.</summary>
    HvacSetpoint,
    /// <summary>HVAC ventilation fan speed stage.</summary>
    FanSpeed,

    // Alarms & Status
    /// <summary>Smoke detector alarm state.</summary>
    SmokeAlarm,
    /// <summary>Water leak detector alarm state.</summary>
    WaterLeak,
    /// <summary>General hardware fault indicator.</summary>
    FaultStatus,
    /// <summary>Enclosure tamper switch triggered.</summary>
    Tamper,
    /// <summary>Device-reported error condition.</summary>
    DeviceError,

    // Multi-sensor / Composite
    /// <summary>Combined multi-sensor reading packet.</summary>
    MultiSensorCombo,

    // Meta / System
    /// <summary>Device Teach-In pairing telegram.</summary>
    DeviceTeachIn,
    /// <summary>Device capability advertisement.</summary>
    DeviceCapability,
    /// <summary>Vendor-specific proprietary payload.</summary>
    ManufacturerSpecific
}
