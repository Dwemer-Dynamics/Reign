<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/readme/reign-title-dark.png">
    <img src="assets/readme/reign-title-light.png" alt="REIGN" height="96">
  </picture>
</p>

<p align="center"><b>AI Kingdom Framework for Mount &amp; Blade II: Bannerlord.</b></p>

<p align="center">
  <a href="https://www.nexusmods.com/mountandblade2bannerlord/mods/15175?tab=files"><img src="https://img.shields.io/badge/Download%20Reign-Nexus%20Mods-d98f40?style=for-the-badge" alt="Download Reign on Nexus Mods"></a>
  <a href="https://dwemerdynamics.com/reign/getting-started/"><img src="https://img.shields.io/badge/Player%20guide-dwemerdynamics.com-555?style=for-the-badge" alt="Player guide"></a>
  <a href="https://discord.gg/NDn9qud2ug"><img src="https://img.shields.io/badge/Discord-Join-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Discord"></a>
  <a href="https://www.patreon.com/DwemerDynamics"><img src="https://img.shields.io/badge/Patreon-Support-F96854?style=for-the-badge&logo=patreon&logoColor=white" alt="Patreon"></a>
</p>

<p align="center">
  <a href="https://github.com/Dwemer-Dynamics/DwemerDistro-Installer/releases/latest"><img src="assets/readme/download-dwemerdistro.png" alt="Download DwemerDistro" width="440"></a>
</p>

## What is Reign?

Reign is a powerful AI roleplay mod for Mount &amp; Blade II: Bannerlord. NPCs remember you, talk their way to real agreements and act on them, in a social and political world that keeps moving.

- **Conversations that matter.** NPCs have personalities, interests, private concerns and their own knowledge. A talk can end in a real deal and a game action.
- **Relationships and households.** Court, marry, raise a family and run a keep with people who remember how you treated them.
- **Rule and politics.** Councils deliberate, governments and diplomacy react, and rulers face the consequences of their choices.
- **Letters and news.** Letters travel, stories carry on, and important world events reach you as news.
- **A deeper campaign.** A longer calendar, recruitment drawn from village population, lasting raid damage and a bundled arena overhaul.

## Get started

You need Mount &amp; Blade II: Bannerlord on Windows and an account with a cloud AI provider.

1. **Install [DwemerDistro](https://github.com/Dwemer-Dynamics/DwemerDistro-Installer/releases/latest).** It runs the Reign server. Check the [requirements](https://dwemerdynamics.com/reign/requirements/) first.
2. **Install the Reign server.** In the DwemerDistro **Quickstart**, click **Update Distro**, select **Reign**, click **Install Selected Mods**, then **Continue to Start Server**.
3. **Set up your AI.** In the DwemerDistro launcher, open the **API Keys** tab and add a key for OpenRouter, NanoGPT or Ollama Cloud. Then on the **Mods** page, click **Open REIGN** and finish **Quick Install** in the Control Center.
4. **Install the required mods:** Harmony, ButterLib, UIExtenderEx and Mod Configuration Menu. The [first session guide](https://dwemerdynamics.com/reign/getting-started/) lists them.
5. **Install Reign and play.** Download Reign from [Nexus Mods](https://www.nexusmods.com/mountandblade2bannerlord/mods/15175?tab=files) and install it. Enable Reign and its dependencies in the Bannerlord launcher, load your campaign and let Reign finish preparing.

## Help

- [Your first session](https://dwemerdynamics.com/reign/getting-started/)
- [Settings and providers](https://dwemerdynamics.com/reign/configuration/) and [saves and backups](https://dwemerdynamics.com/reign/saves-and-backups/)
- [Troubleshooting](https://dwemerdynamics.com/reign/help/)
- Still stuck? Ask in [Discord](https://discord.gg/NDn9qud2ug).

<details>
<summary><b>For developers</b></summary>

For AI assistants and coding agents, start with [AGENTS.md](AGENTS.md).

Reign is the Bannerlord game module. Its local companion server and shared contracts are maintained in [ReignServer](https://github.com/Dwemer-Dynamics/ReignServer). The module ID, folder and assembly are `Reign`; client code uses the `Reign.Client` namespace.

Both source repositories are public. The latest development channel is **unstable**; **dev** is the beta channel and **reign** is the production/default branch. See the [illustrated player guide](docs/user-guide/README.md) for gameplay documentation.

For development, use sibling local checkouts named **Reign** and **ReignServer**, then run `../ReignServer/scripts/Connect-Repositories.ps1`. Server directories are linked into this workspace for integration tools; edit and commit them in ReignServer. Client code, fixed interface assets and integration tools belong here. All work stays local; the two Dwemer-Dynamics repositories are the publishing destinations.

Read [repository recovery](docs/agent/REPOSITORY_RECOVERY.md), [launch implementation](docs/agent/REIGN_LAUNCH_IMPLEMENTATION.md), and [release packaging proof](docs/agent/testing/RELEASE_PACKAGING.md) before building or distributing. The complete Windows preview package has passed an isolated local reinstall, save migration and portrait-discovery repair. On 2026-09-14 the user confirmed the installed build was working and authorized publication of both source repositories.

Installer binaries and independently locked third-party runtime/model downloads are distributed separately from Git. Every first-party game asset, including the complete approved shared portrait seed library under `Reign/PortraitCache/_shared`, is inside the directly distributable `Reign` module folder. Portrait PNGs use Git LFS and `Reign/PortraitCache/shared-portrait-inventory.json` locks every shipped file. Campaign portraits and player state remain outside Git. Execution on a second computer remains separate acceptance work; the available acceptance evidence is from the local reinstall and user testing.

### Get the latest development source

Install Git LFS, then clone both repositories on the same channel:

```powershell
git lfs install
git clone --branch unstable https://github.com/Dwemer-Dynamics/Reign.git
git clone --branch unstable https://github.com/Dwemer-Dynamics/ReignServer.git
git -C Reign lfs pull
& .\ReignServer\scripts\Connect-Repositories.ps1
```

A source checkout needs the licensed Bannerlord installation and the prerequisites in the recovery/build guides. The complete approved first-party portrait libraries are tracked through Git LFS; campaign data, credentials, game-owned assemblies and separately distributed installer binaries are excluded. Native new-game and cross-machine acceptance remain separate from automated source validation.

</details>

## License

See [LICENSE](LICENSE).

<p align="center"><a href="https://dwemerdynamics.com"><sub>A Dwemer Dynamics project</sub></a></p>
