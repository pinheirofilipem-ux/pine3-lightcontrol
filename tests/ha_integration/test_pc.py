"""Luzes do PC (app Pine3 Light Control) pela API WebSocket."""

from homeassistant.config_entries import SOURCE_USER
from homeassistant.const import STATE_OFF, STATE_ON, STATE_UNAVAILABLE
from homeassistant.core import HomeAssistant
from homeassistant.data_entry_flow import FlowResultType
from homeassistant.helpers import entity_registry as er
from homeassistant.setup import async_setup_component
from pytest_homeassistant_custom_component.common import MockConfigEntry

from custom_components.sp110e.const import DOMAIN

GPU = {
    "id": "pc:gpu", "name": "Radeon logo", "effects": ["Static", "Breathing", "Color cycle"],
    "state": {"on": True, "brightness": 200, "color": [255, 0, 0], "effect": "Static"},
}
RAM = {"id": "pc:ram", "name": "Memory", "state": {"on": False, "brightness": 255, "color": [1, 2, 3]}}


async def _connect(ws, lights, name="PC"):
    await ws.send_json_auto_id({"type": "sp110e/pc/connect", "name": name, "lights": lights})
    r = await ws.receive_json()
    assert r["success"], r
    return r["id"], r["result"]


def _entry(lights=()):
    specs = [{"id": li["id"], "name": li["name"], "effects": li.get("effects", [])} for li in lights]
    return MockConfigEntry(domain=DOMAIN, unique_id="pc:pc", title="PC",
                           data={"kind": "pc", "name": "PC", "lights": specs})


async def test_discovered_confirmed_and_controlled(hass: HomeAssistant, hass_ws_client) -> None:
    assert await async_setup_component(hass, DOMAIN, {})
    ws = await hass_ws_client(hass)
    sub, result = await _connect(ws, [GPU, RAM])
    assert result == {"added": False}
    await hass.async_block_till_done()

    flows = hass.config_entries.flow.async_progress()
    assert len(flows) == 1 and flows[0]["step_id"] == "pc_confirm"
    done = await hass.config_entries.flow.async_configure(flows[0]["flow_id"], {})
    assert done["type"] is FlowResultType.CREATE_ENTRY and done["title"] == "PC"
    await hass.async_block_till_done()
    assert (await ws.receive_json())["event"] == {"event": "added"}

    gpu = hass.states.get("light.pc_radeon_logo")
    assert gpu.state == STATE_ON
    assert tuple(gpu.attributes["rgb_color"]) == (255, 0, 0)
    assert gpu.attributes["brightness"] == 200
    assert gpu.attributes["effect"] == "Static"
    assert gpu.attributes["pine3_pc"] == "PC"
    ram = hass.states.get("light.pc_memory")
    assert ram.state == STATE_OFF and "effect_list" not in ram.attributes

    await hass.services.async_call("light", "turn_on", {
        "entity_id": "light.pc_radeon_logo", "rgb_color": [0, 0, 255], "brightness": 128, "effect": "Breathing"},
        blocking=True)
    m = await ws.receive_json()
    assert m["id"] == sub
    assert m["event"] == {"event": "command", "light": "pc:gpu", "on": True, "brightness": 128,
                          "color": [0, 0, 255], "effect": "Breathing"}
    await hass.services.async_call("light", "turn_off", {"entity_id": "light.pc_memory"}, blocking=True)
    assert (await ws.receive_json())["event"] == {"event": "command", "light": "pc:ram", "on": False}

    # A app confirma o estado
    await ws.send_json_auto_id({"type": "sp110e/pc/state", "light": "pc:gpu",
                                "state": {"on": False, "brightness": 128, "color": [0, 0, 255], "effect": None}})
    assert (await ws.receive_json())["success"]
    assert hass.states.get("light.pc_radeon_logo").state == STATE_OFF

    # App fechada: indisponíveis
    await ws.close()
    await hass.async_block_till_done()
    assert hass.states.get("light.pc_radeon_logo").state == STATE_UNAVAILABLE
    assert hass.states.get("light.pc_memory").state == STATE_UNAVAILABLE


async def test_starts_without_the_pc_and_gains_lights(hass: HomeAssistant, hass_ws_client) -> None:
    entry = _entry([GPU])
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    await hass.async_block_till_done()
    assert hass.states.get("light.pc_radeon_logo").state == STATE_UNAVAILABLE

    ws = await hass_ws_client(hass)
    _, result = await _connect(ws, [GPU, RAM])
    assert result == {"added": True}
    await hass.async_block_till_done()
    assert hass.states.get("light.pc_radeon_logo").state == STATE_ON
    assert hass.states.get("light.pc_memory").state == STATE_OFF

    # No outro sistema sem as memórias: continua a existir, indisponível
    await ws.send_json_auto_id({"type": "sp110e/pc/connect", "name": "PC", "lights": [GPU]})
    assert (await ws.receive_json())["event"] == {"event": "replaced"}   # a subscrição anterior
    assert (await ws.receive_json())["result"] == {"added": True}
    await hass.async_block_till_done()
    assert hass.states.get("light.pc_memory").state == STATE_UNAVAILABLE
    assert len(entry.data["lights"]) == 2
    assert not hass.config_entries.flow.async_progress()

    # Removida no HA: a app fica a saber
    assert await hass.config_entries.async_unload(entry.entry_id)
    assert (await ws.receive_json())["event"] == {"event": "removed"}


async def test_old_connection_closing_does_not_drop_the_new_one(hass: HomeAssistant, hass_ws_client) -> None:
    entry = _entry([GPU])
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    a, b = await hass_ws_client(hass), await hass_ws_client(hass)
    await _connect(a, [GPU])
    await _connect(b, [GPU])
    assert (await a.receive_json())["event"] == {"event": "replaced"}
    await a.close()
    await hass.async_block_till_done()
    assert hass.states.get("light.pc_radeon_logo").state == STATE_ON

    # Uma ligação que não é a deste PC não lhe muda o estado
    c = await hass_ws_client(hass)
    await c.send_json_auto_id({"type": "sp110e/pc/state", "light": "pc:gpu", "state": GPU["state"]})
    assert (await c.receive_json())["error"]["code"] == "not_found"


async def test_unsubscribe_and_bad_input(hass: HomeAssistant, hass_ws_client) -> None:
    entry = _entry([GPU])
    entry.add_to_hass(hass)
    assert await hass.config_entries.async_setup(entry.entry_id)
    ws = await hass_ws_client(hass)
    sub, _ = await _connect(ws, [GPU])
    await ws.send_json_auto_id({"type": "unsubscribe_events", "subscription": sub})
    assert (await ws.receive_json())["success"]
    await hass.async_block_till_done()
    assert hass.states.get("light.pc_radeon_logo").state == STATE_UNAVAILABLE

    bad = {**GPU, "state": {**GPU["state"], "color": [1, 2]}}
    for name, lights in (("PC", [bad]), ("!!!", [GPU]), ("PC", [{**GPU, "id": "x y"}])):
        await ws.send_json_auto_id({"type": "sp110e/pc/connect", "name": name, "lights": lights})
        assert (await ws.receive_json())["error"]["code"] == "invalid_format"


async def test_added_by_hand(hass: HomeAssistant, hass_ws_client) -> None:
    r = await hass.config_entries.flow.async_init(DOMAIN, context={"source": SOURCE_USER})
    r = await hass.config_entries.flow.async_configure(r["flow_id"], {"next_step_id": "pc"})
    bad = await hass.config_entries.flow.async_configure(r["flow_id"], {"name": "  "})
    assert bad["errors"] == {"name": "invalid_name"}
    r = await hass.config_entries.flow.async_configure(r["flow_id"], {"name": "PC"})
    assert r["type"] is FlowResultType.CREATE_ENTRY
    await hass.async_block_till_done()
    ws = await hass_ws_client(hass)
    _, result = await _connect(ws, [GPU])
    assert result == {"added": True}
    await hass.async_block_till_done()
    assert er.async_get(hass).async_get("light.pc_radeon_logo").unique_id == "pc:pc:pc:gpu"
