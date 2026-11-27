# Aspirate generated Kubernetes manifests

These files were generated from `Platform.AppHost/Program.cs` with Aspirate 9.1.0 using `aspirate init` and `aspirate generate --skip-build`. Generation included every AppHost component and the Aspire Dashboard. Images use the placeholder registry `localhost:5000` and tag `v1`; configure a registry accessible to your cluster before building/pushing images or applying manifests.

Secret handling was disabled for this generated baseline so no encrypted secret file or real credential is committed. Replace every `REPLACE_WITH_...` value with local credentials before deployment, and keep those values out of version control. The source `Platform.AppHost/manifest.json` contains parameter references, not resolved credentials. The generated Aspire 13 manifest includes `annotated.string` inputs not understood by Aspirate 9.1.0; encoded connection URI fields are therefore placeholders and must be reviewed with the generated configuration before deployment.

To regenerate, run from `Platform.AppHost`: `aspirate init`, then `aspirate generate`. The command used here skipped image build/push because Docker Engine was unavailable. `aspirate apply` requires a configured Kubernetes context, real Secrets, built images, and reviewed database configuration.
