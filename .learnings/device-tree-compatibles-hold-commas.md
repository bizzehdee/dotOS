# Device-tree compatible strings hold commas

Established: 2026-12-19

A device-tree `compatible` string is `vendor,model` (`arm,pl011`, `virtio,mmio`, the Devicetree Specification's
"compatible" property). So a manifest that lists match keys separated by commas splits `dt:arm,pl011` into `dt:arm` and
`pl011`, and the second half is refused as a match key.

**Evidence:** #50. The first `dk-manifest` run on `test-driver` refused its own `[MatchDeviceTree("dotkernel,test-device")]`
with "a bad match key 'test-device'".

**Apply:** never put device-tree compatibles in a comma-separated list. `driver.manifest` has one `match = <key>` line
per key, and `match` is its only repeatable key.
