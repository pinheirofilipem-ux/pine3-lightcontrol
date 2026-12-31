"""O PC com a app Pine3 Light Control: luzes da gráfica e das memórias no Home Assistant.

A app liga-se por WebSocket com o token que já usa e envia "sp110e/pc/connect" com as
luzes que tem. Os comandos do HA seguem como eventos dessa subscrição e a app devolve o
estado com "sp110e/pc/state". Quando a ligação cai, as luzes ficam indisponíveis.
Não depende do Bluetooth nem do resto da integração.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any

import voluptuous as vol

from homeassistant.components import websocket_api
from homeassistant.config_entries import SOURCE_IGNORE, SOURCE_INTEGRATION_DISCOVERY, ConfigEntry
from homeassistant.const import CONF_NAME
from homeassistant.core import HomeAssistant, callback
from homeassistant.helpers import config_validation as cv, discovery_flow
from homeassistant.helpers.dispatcher import async_dispatcher_send
from homeassistant.util import slugify
from homeassistant.util.hass_dict import HassKey

from .const import CONF_KIND, CONF_LIGHTS, DOMAIN, KIND_PC

_BYTE = vol.All(vol.Coerce(int), vol.Range(min=0, max=255))

_STATE_SCHEMA = vol.Schema(
    {
        vol.Required("on"): bool,
        vol.Required("brightness"): _BYTE,
        vol.Required("color"): vol.All([_BYTE], vol.Length(min=3, max=3)),
        vol.Optional("effect"): vol.Any(None, cv.string),
        vol.Optional("available", default=True): bool,
    }
)

_LIGHT_SCHEMA = vol.Schema(
    {
        vol.Required("id"): vol.All(cv.string, vol.Match(r"^[a-z0-9_:]{1,64}$")),
        vol.Required("name"): vol.All(cv.string, vol.Length(min=1, max=64)),
        vol.Optional("effects", default=list): vol.All([cv.string], vol.Length(max=64)),
        vol.Required("state"): _STATE_SCHEMA,
    }
)


def pc_unique_id(name: str) -> str:
    """Identidade do PC: o nome. O Windows e o Linux do mesmo PC partilham-na."""
    return f"pc:{slugify(name)}"


def is_pc(entry: ConfigEntry) -> bool:
    return entry.data.get(CONF_KIND) == KIND_PC


def signal(uid: str) -> str:
    """Algo mudou neste PC (ligação, estado ou lista de luzes)."""
    return f"{DOMAIN}_{uid}"


@dataclass(eq=False)
class PcLink:
    """Uma app ligada."""

    connection: websocket_api.ActiveConnection
    msg_id: int
    states: dict[str, dict[str, Any]] = field(default_factory=dict)

    @callback
    def send(self, event: dict[str, Any]) -> None:
        self.connection.send_message(websocket_api.event_message(self.msg_id, event))


DATA_LINKS: HassKey[dict[str, PcLink]] = HassKey(f"{DOMAIN}_pc_links")


@callback
def async_setup_websocket(hass: HomeAssistant) -> None:
    hass.data[DATA_LINKS] = {}
    websocket_api.async_register_command(hass, _ws_connect)
    websocket_api.async_register_command(hass, _ws_state)


@callback
def _find_entry(hass: HomeAssistant, uid: str) -> ConfigEntry | None:
    return next(
        (
            e
            for e in hass.config_entries.async_entries(DOMAIN, include_ignore=False)
            if e.unique_id == uid and e.source != SOURCE_IGNORE
        ),
        None,
    )


@websocket_api.websocket_command(
    {
        vol.Required("type"): "sp110e/pc/connect",
        vol.Required("name"): vol.All(cv.string, vol.Length(min=1, max=64)),
        vol.Required("lights"): vol.All([_LIGHT_SCHEMA], vol.Length(max=16)),
    }
)
@callback
def _ws_connect(hass: HomeAssistant, connection: websocket_api.ActiveConnection, msg: dict[str, Any]) -> None:
    name: str = msg["name"].strip()
    if not slugify(name, separator="") or slugify(name) == "unknown":
        connection.send_error(msg["id"], websocket_api.ERR_INVALID_FORMAT, "Invalid PC name")
        return
    uid = pc_unique_id(name)
    links = hass.data[DATA_LINKS]
    link = PcLink(connection, msg["id"], {li["id"]: li["state"] for li in msg["lights"]})
    old = links.get(uid)
    links[uid] = link
    if old is not None:
        old.send({"event": "replaced"})

    @callback
    def _closed() -> None:
        # Só se ainda for esta a ligação em uso (a app pode já ter voltado a ligar)
        if links.get(uid) is link:
            del links[uid]
            async_dispatcher_send(hass, signal(uid))

    connection.subscriptions[msg["id"]] = _closed

    specs = [{"id": li["id"], "name": li["name"], "effects": li["effects"]} for li in msg["lights"]]
    entry = _find_entry(hass, uid)
    connection.send_result(msg["id"], {"added": entry is not None})
    if entry is None:
        discovery_flow.async_create_flow(
            hass,
            DOMAIN,
            context={"source": SOURCE_INTEGRATION_DISCOVERY},
            data={CONF_NAME: name, CONF_LIGHTS: specs},
        )
        return
    _remember_lights(hass, entry, specs)
    async_dispatcher_send(hass, signal(uid))


@callback
def _remember_lights(hass: HomeAssistant, entry: ConfigEntry, specs: list[dict[str, Any]]) -> None:
    """Guarda a lista, para as luzes existirem (indisponíveis) com o PC desligado.

    As que faltam mantêm-se: no Linux as memórias podem não estar ativas.
    """
    lights = {li["id"]: li for li in entry.data.get(CONF_LIGHTS, [])}
    lights.update({li["id"]: li for li in specs})
    merged = list(lights.values())
    if merged != entry.data.get(CONF_LIGHTS):
        hass.config_entries.async_update_entry(entry, data={**entry.data, CONF_LIGHTS: merged})


@websocket_api.websocket_command(
    {
        vol.Required("type"): "sp110e/pc/state",
        vol.Required("light"): cv.string,
        vol.Required("state"): _STATE_SCHEMA,
    }
)
@callback
def _ws_state(hass: HomeAssistant, connection: websocket_api.ActiveConnection, msg: dict[str, Any]) -> None:
    for uid, link in hass.data[DATA_LINKS].items():
        if link.connection is connection and msg["light"] in link.states:
            link.states[msg["light"]] = msg["state"]
            connection.send_result(msg["id"])
            async_dispatcher_send(hass, signal(uid))
            return
    connection.send_error(msg["id"], websocket_api.ERR_NOT_FOUND, "PC not connected or unknown light")


@callback
def get_link(hass: HomeAssistant, entry: ConfigEntry) -> PcLink | None:
    return hass.data[DATA_LINKS].get(entry.unique_id or "")


@callback
def notify(hass: HomeAssistant, entry: ConfigEntry, event: str) -> None:
    """Avisa a app de que o PC foi adicionado ou removido no HA."""
    if (link := get_link(hass, entry)) is not None:
        link.send({"event": event})
