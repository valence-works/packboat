namespace Packboat.ThirdPartyNotices;

/// <summary>The programs that deploy/azure/Dockerfile downloads or copies into an image. Ubuntu packages keep their own notices in /usr/share/doc.</summary>
internal static class Programs
{
    private static readonly Component[] All =
    [
        Create("pulumi", "Apache-2.0", "Copyright Pulumi Corporation", "https://github.com/pulumi/pulumi"),
        Create("pulumi-resource-azure", "Apache-2.0", "Copyright Pulumi Corporation", "https://github.com/pulumi/pulumi-azure"),
        // Part of pulumi-resource-azure. This license requires telling people where the source is.
        Create("terraform-provider-azurerm", "MPL-2.0", "Copyright (c) 2017 HashiCorp, Inc.", "https://github.com/hashicorp/terraform-provider-azurerm"),
        Create("pulumi-resource-azure-native", "Apache-2.0", "Copyright Pulumi Corporation", "https://github.com/pulumi/pulumi-azure-native"),
        Create("docker", "Apache-2.0", "Copyright Docker, Inc.", "https://github.com/docker/cli", Notices.Text("docker-cli-NOTICE")),
        Create("docker-buildx", "Apache-2.0", "Copyright Docker, Inc.", "https://github.com/docker/buildx")
    ];

    internal static Component Find(string name) =>
        All.FirstOrDefault(program => program.Name == name) ?? throw new NoticeException($"Add the program {name} and its license to {nameof(Programs)}.cs.");

    private static Component Create(string name, string license, string copyright, string source, params string[] texts) =>
        new(name, "", license, copyright, source, texts, false);
}
