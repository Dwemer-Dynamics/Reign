# Reign

<p align="center"><b>AI-driven lords, court and dialogue for Mount &amp; Blade II: Bannerlord.</b></p>

<p align="center">
  <a href="https://www.nexusmods.com/mountandblade2bannerlord/mods/15175?tab=files"><img src="https://img.shields.io/badge/Download-Nexus%20Mods-d98f40?style=for-the-badge" alt="Download Reign on Nexus Mods"></a>
  <a href="https://dwemerdynamics.com/reign/"><img src="https://img.shields.io/badge/Player%20guide-dwemerdynamics.com-555?style=for-the-badge" alt="Reign player guide"></a>
  <a href="https://www.youtube.com/watch?v=1uw1csu7W_M"><img src="https://img.shields.io/badge/Video-YouTube-FF0000?style=for-the-badge&logo=youtube&logoColor=white" alt="Reign video"></a>
  <a href="https://discord.gg/NDn9qud2ug"><img src="https://img.shields.io/badge/Discord-Join-5865F2?style=for-the-badge&logo=discord&logoColor=white" alt="Discord"></a>
  <a href="https://www.patreon.com/DwemerDynamics"><img src="https://img.shields.io/badge/Patreon-Support-F96854?style=for-the-badge&logo=patreon&logoColor=white" alt="Patreon"></a>
</p>

## What is Reign?

Reign is an AI roleplay mod for Bannerlord. NPCs have personalities, relationships, private concerns and their own knowledge. Conversations can lead to real agreements and game actions.

- **Talk to anyone.** Speak with lords, companions and townsfolk in your own words, alone or in Party Chat.
- **Remembered relationships.** People remember what you did and said, and families grow and change.
- **Letters and news.** Letters travel across the map, and important world events reach you as news.
- **Rule a realm.** Councils deliberate, diplomacy and spymasters act, and rulers face consequences.
- **A tougher world.** Recruitment draws on village population, raids leave lasting damage and armies have real upkeep.

Watch the [Reign video](https://www.youtube.com/watch?v=1uw1csu7W_M) to see it in play.

## Get started

You need Bannerlord on Windows and an account with a supported cloud AI provider.

1. **Install [DwemerDistro](https://github.com/Dwemer-Dynamics/DwemerDistro-Installer/releases/latest)** and open the DwemerDistro launcher.
2. **Add your AI key.** In the launcher's **API Keys** tab, add a Global API key.
3. **Install Reign.** Install the Reign server from the launcher's Reign page, and get the Reign game module from [Nexus Mods](https://www.nexusmods.com/mountandblade2bannerlord/mods/15175?tab=files).
4. **Enable the Reign module** in the Bannerlord launcher, with the required dependencies listed in [Start here](https://dwemerdynamics.com/reign/getting-started/).
5. **Check the server, then play.** Open the Control Center at http://127.0.0.1:8089 and check its health before loading a campaign.

Read [Start here](https://dwemerdynamics.com/reign/getting-started/) for your first session.

## Help

- [Reign player guide](https://dwemerdynamics.com/reign/)
- [Requirements](https://dwemerdynamics.com/reign/requirements/) and [Troubleshooting](https://dwemerdynamics.com/reign/help/)
- Still stuck? Ask in [Discord](https://discord.gg/NDn9qud2ug).

## Development

Reign is the Bannerlord game module. Its local companion server and shared contracts are maintained in [ReignServer](https://github.com/Dwemer-Dynamics/ReignServer). The module ID, folder and assembly are `Reign`; client code uses the `Reign.Client` namespace. Read [AGENTS.md](AGENTS.md) before working on either repository.

Both source repositories are public. Development flows **unstable** -> **dev** -> **reign**: **unstable** is the latest development channel and the GitHub default branch, **dev** is the beta channel and **reign** is the release channel.

For development, use sibling local checkouts named **Reign** and **ReignServer**, then run `../ReignServer/scripts/Connect-Repositories.ps1`. Server directories are linked into this workspace for integration tools; edit and commit them in ReignServer. Client code, fixed interface assets and integration tools belong here. All work stays local; the two Dwemer-Dynamics repositories are the publishing destinations.

Read [repository recovery](docs/agent/REPOSITORY_RECOVERY.md), [launch implementation](docs/agent/REIGN_LAUNCH_IMPLEMENTATION.md), and [release packaging proof](docs/agent/testing/RELEASE_PACKAGING.md) before building or distributing.

Installer binaries and independently locked third-party runtime/model downloads are distributed separately from Git. Every first-party game asset, including the complete approved shared portrait seed library under `Reign/PortraitCache/_shared`, is inside the directly distributable `Reign` module folder. Portrait PNGs use Git LFS and `Reign/PortraitCache/shared-portrait-inventory.json` locks every shipped file. Campaign portraits and player state remain outside Git.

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

<p align="center"><a href="https://dwemerdynamics.com"><sub>A Dwemer Dynamics project</sub></a></p>
