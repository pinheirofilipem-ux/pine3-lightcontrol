"""Luzes do PC (logótipo da gráfica, memórias), controladas pela app Pine3 Light Control."""

from __future__ import annotations

from typing import Any

from homeassistant.components.light import (
    ATTR_BRIGHTNESS,
    ATTR_EFFECT,
    ATTR_RGB_COLOR,
    ColorMode,
    LightEntity,
    LightEntityFeature,
)
from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant, callback
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers.device_registry import DeviceInfo
from homeassistant.helpers.dispatcher import async_dispatcher_connect
from homeassistant.helpers.entity_platform import AddConfigEntryEntitiesCallback

from .const import CONF_LIGHTS, DOMAIN
from .pc import get_link, signal


@callback
def async_setup_pc_lights(
    hass: HomeAssistant, entry: ConfigEntry, async_add_entities: AddConfigEntryEntitiesCallback
) -> None:
    known: set[str] = set()

    @callback
    def _add_new() -> None:
        new = [li for li in entry.data.get(CONF_LIGHTS, []) if li["id"] not in known]
        known.update(li["id"] for li in new)
        if new:
            async_add_entities([PcLight(entry, li) for li in new])

    _add_new()
    entry.async_on_unload(async_dispatcher_connect(hass, signal(entry.unique_id), _add_new))


class PcLight(LightEntity):
    _attr_has_entity_name = True
    _attr_should_poll = False
    _attr_color_mode = ColorMode.RGB
    _attr_supported_color_modes = {ColorMode.RGB}

    def __init__(self, entry: ConfigEntry, light: dict[str, Any]) -> None:
        self._entry = entry
        self._light_id: str = light["id"]
        self._attr_name = light["name"]
        self._attr_unique_id = f"{entry.unique_id}:{light['id']}"
        if light["effects"]:
            self._attr_supported_features = LightEntityFeature.EFFECT
            self._attr_effect_list = light["effects"]
        # A app usa este atributo para não voltar a mostrar as suas próprias luzes
        self._attr_extra_state_attributes = {"pine3_pc": entry.title}
        self._attr_device_info = DeviceInfo(
            identifiers={(DOMAIN, entry.unique_id)},
            name=entry.title,
            manufacturer="Pine3",
            model="Pine3 Light Control",
        )

    async def async_added_to_hass(self) -> None:
        self.async_on_remove(
            async_dispatcher_connect(self.hass, signal(self._entry.unique_id), self.async_write_ha_state)
        )

    @property
    def _state(self) -> dict[str, Any] | None:
        link = get_link(self.hass, self._entry)
        return link.states.get(self._light_id) if link else None

    @property
    def available(self) -> bool:
        s = self._state
        return s is not None and s["available"]

    @property
    def is_on(self) -> bool | None:
        return s["on"] if (s := self._state) else None

    @property
    def brightness(self) -> int | None:
        return max(1, s["brightness"]) if (s := self._state) else None

    @property
    def rgb_color(self) -> tuple[int, int, int] | None:
        return tuple(s["color"]) if (s := self._state) else None

    @property
    def effect(self) -> str | None:
        return s.get("effect") if (s := self._state) else None

    def _command(self, **command: Any) -> None:
        link = get_link(self.hass, self._entry)
        if link is None:
            raise HomeAssistantError(f"{self._entry.title}: Pine3 Light Control is not connected")
        link.send({"event": "command", "light": self._light_id, **command})

    async def async_turn_on(self, **kwargs: Any) -> None:
        command: dict[str, Any] = {"on": True}
        if (v := kwargs.get(ATTR_BRIGHTNESS)) is not None:
            command["brightness"] = v
        if (v := kwargs.get(ATTR_RGB_COLOR)) is not None:
            command["color"] = list(v)
        if (v := kwargs.get(ATTR_EFFECT)) is not None:
            command["effect"] = v
        self._command(**command)

    async def async_turn_off(self, **kwargs: Any) -> None:
        self._command(on=False)
