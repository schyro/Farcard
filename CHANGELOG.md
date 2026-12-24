# Changelog

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project follows [Semantic Versioning](https://semver.org/).

## [0.1.0] - Unreleased

### Added

- Baking of prefabs and scene objects into octahedral impostors, for any material with a `UniversalGBuffer` pass.
- Cards cut into eight strips that follow the silhouette, eight bytes per view. Small impostors switch to a whole card through Mesh LOD.
- Forward+, Deferred, shadow, depth and depth-normals passes with correct depth, LOD crossfade and GPU Resident Drawer support.
- One-click setup that adds the impostor as the last level of a LODGroup, with Undo.
- Baker window with a preview that shows the strips.
- Baking again updates the existing asset and keeps all references.
