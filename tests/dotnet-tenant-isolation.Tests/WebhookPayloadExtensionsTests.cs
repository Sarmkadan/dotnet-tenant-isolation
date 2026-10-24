#nullable enable

using FluentAssertions;
using TenantIsolation.Integration;
using Xunit;

namespace TenantIsolation.Tests;

/// <summary>
/// Unit tests for <see cref="WebhookPayloadExtensions"/> class.
/// Tests signature validation, JSON serialization of payload data, timestamp recency checks and event summaries.
/// </summary>
public class WebhookPayloadExtensionsTests
{
	private const string Secret = "test-webhook-secret";

	private static WebhookPayload CreatePayload(object? data = null) => new()
	{
		EventId = "evt-1",
		EventType = "TenantCreated",
		TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
		Timestamp = new DateTime(2026, 10, 24, 12, 30, 0, DateTimeKind.Utc),
		Data = data
	};

	/// <summary>
	/// A payload whose <c>Signature</c> does not match the HMAC of its serialized form is rejected.
	/// </summary>
	[Fact]
	public void ValidateSignature_WithMismatchedSignature_ReturnsFalse()
	{
		var payload = CreatePayload(new { Id = 1 });
		payload.Signature = "DEADBEEF";

		payload.ValidateSignature(Secret).Should().BeFalse();
	}

	/// <summary>
	/// A null or empty secret and an empty signature are rejected before any HMAC is computed.
	/// </summary>
	[Fact]
	public void ValidateSignature_WithInvalidArguments_Throws()
	{
		var payload = CreatePayload();

		Action nullSecret = () => payload.ValidateSignature(null!);
		Action emptySecret = () => payload.ValidateSignature(string.Empty);
		Action emptySignature = () => payload.ValidateSignature(Secret);

		nullSecret.Should().Throw<ArgumentNullException>();
		emptySecret.Should().Throw<ArgumentException>();
		emptySignature.Should().Throw<ArgumentException>();
	}

	/// <summary>
	/// <c>ToJson</c> serializes <c>Data</c> as compact JSON using default property names.
	/// </summary>
	[Fact]
	public void ToJson_WithData_ReturnsCompactJsonOfData()
	{
		var payload = CreatePayload(new { Id = 42, Name = "acme" });

		payload.ToJson().Should().Be("{\"Id\":42,\"Name\":\"acme\"}");
	}

	/// <summary>
	/// <c>ToJson</c> returns the JSON literal <c>null</c> when <c>Data</c> is not set.
	/// </summary>
	[Fact]
	public void ToJson_WithNullData_ReturnsNullLiteral()
	{
		CreatePayload(null).ToJson().Should().Be("null");
	}

	/// <summary>
	/// A timestamp one minute old is recent within a five-minute window.
	/// </summary>
	[Fact]
	public void IsRecent_WithTimestampInsideMaxAge_ReturnsTrue()
	{
		var payload = CreatePayload();
		payload.Timestamp = DateTime.UtcNow.AddMinutes(-1);

		payload.IsRecent(TimeSpan.FromMinutes(5)).Should().BeTrue();
	}

	/// <summary>
	/// A timestamp two hours old is not recent within a one-hour window.
	/// </summary>
	[Fact]
	public void IsRecent_WithTimestampOlderThanMaxAge_ReturnsFalse()
	{
		var payload = CreatePayload();
		payload.Timestamp = DateTime.UtcNow.AddHours(-2);

		payload.IsRecent(TimeSpan.FromHours(1)).Should().BeFalse();
	}

	/// <summary>
	/// <c>GetEventSummary</c> combines event type, event ID and the UTC round-trip timestamp.
	/// </summary>
	[Fact]
	public void GetEventSummary_ReturnsTypeIdAndRoundTripTimestamp()
	{
		CreatePayload().GetEventSummary()
			.Should().Be("TenantCreated (ID: evt-1) @ 2026-10-24T12:30:00.0000000Z");
	}

	/// <summary>
	/// Every public member rejects a null payload with <see cref="ArgumentNullException"/>.
	/// </summary>
	[Fact]
	public void PublicMembers_WithNullPayload_ThrowArgumentNullException()
	{
		WebhookPayload payload = null!;

		Action validate = () => payload.ValidateSignature(Secret);
		Action toJson = () => payload.ToJson();
		Action isRecent = () => payload.IsRecent(TimeSpan.FromMinutes(1));
		Action summary = () => payload.GetEventSummary();

		validate.Should().Throw<ArgumentNullException>();
		toJson.Should().Throw<ArgumentNullException>();
		isRecent.Should().Throw<ArgumentNullException>();
		summary.Should().Throw<ArgumentNullException>();
	}
}
