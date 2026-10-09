#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace TenantIsolation.Models;

/// <summary>
/// Stores tenant-specific configuration settings
/// </summary>
public class TenantConfiguration
{
    /// <summary>
    /// Unique identifier for this configuration record
    /// </summary>
    [Key]
    public Guid Id { get; set; }

    /// <summary>
    /// Associated tenant identifier
    /// </summary>
    [Required]
    public Guid TenantId { get; set; }

    /// <summary>
    /// Configuration key (e.g., "features:api:enabled")
    /// </summary>
    [Required]
    [StringLength(255)]
    public string Key { get; set; } = null!;

    /// <summary>
    /// Configuration value stored as string/JSON
    /// </summary>
    [Required]
    public string Value { get; set; } = null!;

    /// <summary>
    /// Optional description of what this configuration controls
    /// </summary>
    [StringLength(500)]
    public string? Description { get; set; }

    /// <summary>
    /// Value type for deserialization (string, int, bool, json, etc.)
    /// </summary>
    [StringLength(50)]
    public string ValueType { get; set; } = "string";

    /// <summary>
    /// Whether this configuration is encrypted
    /// </summary>
    public bool IsEncrypted { get; set; }

    /// <summary>
    /// Is this configuration required for tenant operation
    /// </summary>
    public bool IsRequired { get; set; }

    /// <summary>
    /// Whether this configuration can be overridden at runtime
    /// </summary>
    public bool IsOverridable { get; set; } = true;

    /// <summary>
    /// When this configuration was created
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When this configuration was last modified
    /// </summary>
    public DateTime ModifiedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Navigation property to tenant
    /// </summary>
    [ForeignKey(nameof(TenantId))]
    public virtual Tenant? Tenant { get; set; }

    /// <summary>
    /// Parses <see cref="Value"/> into the requested type.
    /// Primitive parsing is driven by <see cref="ValueType"/>; any other type is cast
    /// from the raw string, and "json" values are deserialized with System.Text.Json.
    /// </summary>
    /// <typeparam name="T">The target type to convert the value to.</typeparam>
    /// <returns>The parsed value, or the deserialized result for "json" values.</returns>
    /// <exception cref="FormatException">Thrown when <see cref="Value"/> cannot be parsed as a number or boolean.</exception>
    /// <exception cref="InvalidCastException">Thrown when the raw string cannot be cast to <typeparamref name="T"/>.</exception>
    public T? GetValueAs<T>()
    {
        return ValueType.ToLowerInvariant() switch
        {
            "bool" => (T)(object)bool.Parse(Value),
            "int" or "int32" => (T)(object)int.Parse(Value, System.Globalization.CultureInfo.InvariantCulture),
            "long" or "int64" => (T)(object)long.Parse(Value, System.Globalization.CultureInfo.InvariantCulture),
            "decimal" => (T)(object)decimal.Parse(Value, System.Globalization.CultureInfo.InvariantCulture),
            "double" => (T)(object)double.Parse(Value, System.Globalization.CultureInfo.InvariantCulture),
            "json" => System.Text.Json.JsonSerializer.Deserialize<T>(Value),
            _ => (T)(object)Value
        };
    }

    /// <summary>
    /// Stores a typed object into <see cref="Value"/> and updates <see cref="ValueType"/>.
    /// A null argument clears <see cref="Value"/> to an empty string. Updates <see cref="ModifiedAt"/>
    /// except when the value is null.
    /// </summary>
    /// <typeparam name="T">The type of the value being stored.</typeparam>
    /// <param name="value">The value to store. Complex types are serialized to JSON.</param>
    public void SetValue<T>(T value)
    {
        if (value == null)
        {
            Value = "";
            return;
        }

        Value = value switch
        {
            bool b => b.ToString(),
            int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            long l => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
            decimal d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
            double d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
            string s => s,
            _ => System.Text.Json.JsonSerializer.Serialize(value)
        };

        ValueType = value switch { bool => "bool", int => "Int32", long => "Int64", decimal => "Decimal", double => "Double", string => "string", _ => "json" };
        ModifiedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Validates this configuration against business rules: non-empty key, a value when
    /// <see cref="IsRequired"/> is set, and a minimum length for <see cref="IsEncrypted"/> values.
    /// </summary>
    /// <param name="errorMessage">When validation fails, a description of the first rule violated; otherwise null.</param>
    /// <returns>True if the configuration passes all rules; otherwise false.</returns>
    public bool IsValid(out string? errorMessage)
    {
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(Key))
        {
            errorMessage = "Configuration key cannot be empty";
            return false;
        }

        if (string.IsNullOrWhiteSpace(Value) && IsRequired)
        {
            errorMessage = "Required configuration value cannot be empty";
            return false;
        }

        if (IsEncrypted && Value.Length < 16)
        {
            errorMessage = "Encrypted values must meet minimum length requirements";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Returns a string representation that avoids exposing secrets in output
    /// </summary>
    /// <returns>A concise human-readable representation of the configuration</returns>
    public override string ToString()
    {
        string valueDisplay;
        if (string.IsNullOrEmpty(Value))
        {
            valueDisplay = "[empty]";
        }
        else if (IsEncrypted)
        {
            valueDisplay = "[REDACTED]";
        }
        else
        {
            // For non-encrypted values, show first 20 chars + ellipsis if longer
            if (Value.Length <= 20)
            {
                valueDisplay = Value;
            }
            else
            {
                valueDisplay = Value.Substring(0, 20) + "...";
            }
        }

        return $"TenantConfiguration {{ Id={Id}, TenantId={TenantId}, Key={Key}, Value={valueDisplay}, ValueType={ValueType}, IsEncrypted={IsEncrypted}, IsRequired={IsRequired}, IsOverridable={IsOverridable} }}";
    }
}
