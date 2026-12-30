# Host tests do not check the rights of capabilities

Established: 2026-12-30 (#186)

`HostIpc` endpoints and notifications carry no rights, so what the kernel refuses passes on the host. `Notification.ForSignalling` gives a capability that can signal
and be passed on, but not duplicated: a second `ForSignalling` on it gives `MissingRights`.

**Evidence:** `GuiWindow.PickFile` made a signaller and gave it to `NativeApi.PickFile`, which made one of that. All host tests passed; the first try in a guest said
"cannot ask for a file: 7".

A session that FileSystem gives is the same (#228): ApiNative could not copy one for an app, and every file command failed in the guest only. A service that gives a
capability to somebody who hands copies on makes it with `ForSharing`, not `ForSending`.

**Apply:** run each new path on which a capability is passed on in a guest, at least once. When a method takes a notification and makes its own signaller, say so, and give it
the original.
