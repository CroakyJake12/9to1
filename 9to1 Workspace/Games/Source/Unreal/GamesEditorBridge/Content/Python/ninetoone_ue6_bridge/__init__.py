"""9to1 Games Editor Bridge — UE6 editor plugin content module.

The transport (protocol.py, server.py) has no Unreal import, so it can be
exercised with a fixture command handler outside the editor. The real editor
adapter is editor_adapter.py and only runs inside the Unreal Editor 6 process.
"""
