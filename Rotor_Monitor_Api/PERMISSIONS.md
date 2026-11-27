# Rotor permission catalog

Central authentication integration follows CameraGateway: permission constants,
policies registered from `PermissionCatalog.All`, permission claims in the signed
JWT, and roles/permissions returned by `/auth/me`.

Register `rotor.machines.location.edit` in the central system and assign it only
to `Admin` and `Rotor_Admin`. The handoff manifest is `permission-catalog.json`;
it is not automatically synchronized with the central system.

Both admin roles also have access without an explicit permission claim, like
CameraGateway's admin override. Other authenticated users retain existing access
to ordinary pages. They cannot edit location without an explicit central grant.
As in CameraGateway, assigning this permission to another role would grant that
role edit access, so the central role mapping must enforce the admin-only rule.

Accepted permission claim names: `permission`, `permissions`, `scope`, `scp`.
Accepted role claim names: `role`, `roles`, the standard role claim URI.
Values support strings, JSON string arrays, and space/comma/semicolon-delimited
lists. Claims are used only after existing JWT authentication succeeds.

`/auth/me` returns explicit `permissions`, normalized `roles`, and the effective
`canEditMachineLocation` flag used by the UI. The location endpoint uses the same
permission check. No new restrictions are applied to ordinary read endpoints.
