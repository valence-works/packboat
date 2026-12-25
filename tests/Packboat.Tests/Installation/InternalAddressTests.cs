using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Installation;

public sealed class InternalAddressTests
{
    [Theory]
    [InlineData("http://keycloak:8080/identity")]
    [InlineData("http://portal:8080/")]
    [InlineData("http://localhost:5000/")]
    [InlineData("http://127.0.0.1:5000/")]
    public void A_neighbour_on_the_same_machine_may_be_reached_without_encryption(string address) => Check(InternalAddress.Accepts(new Uri(address)));

    [Theory]
    [InlineData("http://packboat.example.com/")]
    [InlineData("http://10.0.0.5/")]
    [InlineData("http://[fd00::5]/")]
    [InlineData("http://167772165/")]
    [InlineData("http://portal./")]
    [InlineData("http://packboat\u3002com/")]
    [InlineData("http://packboat\uFF0Ecom/")]
    [InlineData("ftp://portal/")]
    [InlineData("http://someone:secret@portal/")]
    public void Anything_else_needs_https(string address) => Check(!InternalAddress.Accepts(new Uri(address)));

    [Fact]
    public void Https_is_accepted_anywhere() => Check(InternalAddress.Accepts(new Uri("https://packboat.example.com/")));

    [Theory]
    [InlineData(null)]
    [InlineData("runner")]
    [InlineData("http://runner.example.com/")]
    public void A_program_does_not_start_with_an_address_that_is_not_safe(string? address) => Assert.Contains("Runner:Endpoint",
        Assert.Throws<InvalidOperationException>(() => InternalAddress.Require(Settings.Of(("Runner:Endpoint", address)), "Runner:Endpoint")).Message, StringComparison.Ordinal);
}
