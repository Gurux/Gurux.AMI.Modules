using System.Text.Json.Nodes;
using Gurux.AMI.ScriptManagement;
using Gurux.DLMS.AMI.Module;
using Microsoft.Extensions.Configuration;
using Xunit;

public sealed class SettingsSchemaTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"GitHubUserName\":\"publisher\",\"GitHubToken\":\"encrypted-token\",\"$state\":{\"pending\":1},\"$resources\":{\"owner\":\"saved\"}}")]
    public void UnversionedSettingsUpgradeWithoutLosingConfigurationOrState(string settings)
    {
        var builder = new AmiModuleBuilder("Gurux.AMI.ScriptManagement", new ConfigurationBuilder().Build(), new EmptySettings());
        new GXScriptManagementModule().Configure(builder);
        var normalized = JsonNode.Parse(builder.SettingsSchema!.Normalize(settings))!.AsObject();
        Assert.Equal(1, normalized["$schemaVersion"]!.GetValue<int>());
        if (settings != "{}")
        {
            Assert.Equal("publisher", normalized["GitHubUserName"]!.GetValue<string>());
            Assert.Equal("encrypted-token", normalized["GitHubToken"]!.GetValue<string>());
            Assert.Equal(1, normalized["$state"]!["pending"]!.GetValue<int>());
            Assert.Equal("saved", normalized["$resources"]!["owner"]!.GetValue<string>());
        }
    }

    [Fact]
    public void MigrationStillRejectsInvalidUsernameAndFutureSchema()
    {
        var builder = new AmiModuleBuilder("Gurux.AMI.ScriptManagement", new ConfigurationBuilder().Build(), new EmptySettings());
        new GXScriptManagementModule().Configure(builder);
        Assert.Throws<ArgumentException>(() => builder.SettingsSchema!.Normalize("{\"GitHubUserName\":\"bad/name\"}"));
        Assert.Throws<InvalidOperationException>(() => builder.SettingsSchema!.Normalize("{\"$schemaVersion\":2}"));
    }

    private sealed class EmptySettings : IGXAmiModuleSettingsSnapshot
    {
        public string? Value => null;
        public T Read<T>() where T : new() => new();
        public Task<T> ReadStateAsync<T>(CancellationToken cancellationToken = default) where T : class, new() => Task.FromResult(new T());
        public Task<T> UpdateStateAsync<T>(Action<T> update, CancellationToken cancellationToken = default) where T : class, new() => throw new NotSupportedException();
    }
}