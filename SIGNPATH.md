# SignPath Foundation

This repository is public and MIT-licensed. The workflow in
`.github/workflows/windows-signed-beta.yml` builds the Windows executable on a
GitHub-hosted runner, submits that exact artifact to SignPath, verifies the
returned Authenticode signature, and publishes the signed executable as a
separate workflow artifact.

## Project setup

After SignPath accepts the project, configure these GitHub values.

- Secret `SIGNPATH_API_TOKEN`
- Secret `SIGNPATH_ORGANIZATION_ID`
- Variable `SIGNPATH_PROJECT_SLUG`
- Variable `SIGNPATH_SIGNING_POLICY_SLUG`
- Variable `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG`

The workflow does not publish the unsigned executable as a release asset. A
release process must use the `switchbox-windows-signed` artifact only after the
signature verification step passes.

## Application details

- Project `CPAplus-Quota`
- Repository `WanDa249/CPAplus-Quota`
- License MIT
- Build entry point `build.ps1`
- Output `SwitchboxQuota.exe`
- Target Windows x64 and .NET Framework 4.8
