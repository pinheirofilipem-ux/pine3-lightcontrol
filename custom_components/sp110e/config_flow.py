"""Configuração: SP110E (descoberta por Bluetooth ou manual) e PC (anunciado pela app)."""

from __future__ import annotations

import re
from typing import Any

import voluptuous as vol

from homeassistant.components.bluetooth import (
    BluetoothServiceInfoBleak,
    async_ble_device_from_address,
    async_discovered_service_info,
)
from homeassistant.config_entries import ConfigFlow, ConfigFlowResult
from homeassistant.const import CONF_ADDRESS, CONF_NAME

from .const import (
    ADVERTISED_SERVICE_UUID,
    CONF_KIND,
    CONF_LIGHTS,
    DEFAULT_NAME,
    DEFAULT_PC_NAME,
    DEVICE_NAMES,
    DOMAIN,
    GATT_SERVICE_UUID,
    KIND_PC,
)
from .pc import pc_unique_id

_MAC = re.compile(r"^[0-9A-Fa-f]{2}([:-][0-9A-Fa-f]{2}){5}$")


def _is_sp110e(info: BluetoothServiceInfoBleak) -> bool:
    uuids = {u.lower() for u in info.service_uuids}
    return (
        (info.name or "").upper().startswith(DEVICE_NAMES)
        or ADVERTISED_SERVICE_UUID in uuids
        or GATT_SERVICE_UUID in uuids
    )


def _name(info: BluetoothServiceInfoBleak) -> str:
    """Nome anunciado; sem resposta ao scan o HA só conhece o endereço."""
    name = (info.name or "").strip()
    if not name or _MAC.match(name) or name.replace("-", ":").upper() == info.address.upper():
        return DEFAULT_NAME
    return name


def _title(info: BluetoothServiceInfoBleak) -> str:
    return f"{_name(info)} {info.address[-5:]}"


class Sp110eConfigFlow(ConfigFlow, domain=DOMAIN):
    """Fluxo de configuração."""

    VERSION = 1

    def __init__(self) -> None:
        self._discovery: BluetoothServiceInfoBleak | None = None
        self._found: dict[str, BluetoothServiceInfoBleak] = {}
        self._pc: dict[str, Any] = {}

    async def async_step_bluetooth(self, discovery_info: BluetoothServiceInfoBleak) -> ConfigFlowResult:
        """O HA encontrou um SP110E."""
        await self.async_set_unique_id(discovery_info.address.upper())
        self._abort_if_unique_id_configured()
        self._discovery = discovery_info
        self.context["title_placeholders"] = {"name": _title(discovery_info)}
        return await self.async_step_bluetooth_confirm()

    async def async_step_bluetooth_confirm(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        assert self._discovery is not None
        if user_input is not None:
            return self._create(self._discovery)
        self._set_confirm_only()
        return self.async_show_form(
            step_id="bluetooth_confirm",
            description_placeholders={"name": _title(self._discovery)},
        )

    # ── PC com a app Pine3 Light Control ──

    async def async_step_integration_discovery(self, discovery_info: dict[str, Any]) -> ConfigFlowResult:
        """A app ligou-se e este PC ainda não está configurado."""
        await self.async_set_unique_id(pc_unique_id(discovery_info[CONF_NAME]))
        self._abort_if_unique_id_configured()
        self._pc = discovery_info
        self.context["title_placeholders"] = {"name": f"{discovery_info[CONF_NAME]} (Pine3 Light Control)"}
        return await self.async_step_pc_confirm()

    async def async_step_pc_confirm(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        if user_input is not None:
            return self._create_pc(self._pc[CONF_NAME], self._pc[CONF_LIGHTS])
        self._set_confirm_only()
        return self.async_show_form(
            step_id="pc_confirm",
            description_placeholders={
                "name": self._pc[CONF_NAME],
                "lights": ", ".join(li["name"] for li in self._pc[CONF_LIGHTS]),
            },
        )

    async def async_step_pc(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        """Adicionado à mão, antes de a app se ligar: as luzes aparecem na primeira ligação."""
        errors: dict[str, str] = {}
        if user_input is not None:
            name = user_input[CONF_NAME].strip()
            if pc_unique_id(name) in ("pc:", "pc:unknown"):
                errors[CONF_NAME] = "invalid_name"
            else:
                await self.async_set_unique_id(pc_unique_id(name), raise_on_progress=False)
                self._abort_if_unique_id_configured()
                return self._create_pc(name, [])
        return self.async_show_form(
            step_id="pc",
            data_schema=vol.Schema({vol.Required(CONF_NAME, default=DEFAULT_PC_NAME): str}),
            errors=errors,
        )

    def _create_pc(self, name: str, lights: list[dict[str, Any]]) -> ConfigFlowResult:
        return self.async_create_entry(title=name, data={CONF_KIND: KIND_PC, CONF_NAME: name, CONF_LIGHTS: lights})

    async def async_step_user(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        """Adicionado à mão: fita LED ou PC."""
        return self.async_show_menu(step_id="user", menu_options=["controller", "pc"])

    # ── SP110E ──

    async def async_step_controller(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        """Adicionado à mão: lista os SP110E que o HA está a ver."""
        if user_input is not None:
            address = user_input[CONF_ADDRESS]
            await self.async_set_unique_id(address.upper(), raise_on_progress=False)
            self._abort_if_unique_id_configured()
            return self._create(self._found[address])

        current = self._async_current_ids(include_ignore=False)
        for info in async_discovered_service_info(self.hass, connectable=True):
            if _is_sp110e(info) and info.address.upper() not in current:
                self._found[info.address] = info
        if not self._found:
            return await self.async_step_manual()

        return self.async_show_form(
            step_id="controller",
            data_schema=vol.Schema(
                {vol.Required(CONF_ADDRESS): vol.In({a: f"{_title(i)} ({a})" for a, i in self._found.items()})}
            ),
        )

    async def async_step_manual(self, user_input: dict[str, Any] | None = None) -> ConfigFlowResult:
        """Nada encontrado automaticamente: escrever o endereço (ex.: 65:56:04:0A:1E:B5)."""
        errors: dict[str, str] = {}
        if user_input is not None:
            address = user_input[CONF_ADDRESS].strip().upper().replace("-", ":")
            if not _MAC.match(address):
                errors[CONF_ADDRESS] = "invalid_address"
            elif async_ble_device_from_address(self.hass, address, connectable=True) is None:
                errors[CONF_ADDRESS] = "not_in_range"
            else:
                await self.async_set_unique_id(address, raise_on_progress=False)
                self._abort_if_unique_id_configured()
                return self.async_create_entry(
                    title=f"{DEFAULT_NAME} {address[-5:]}",
                    data={CONF_ADDRESS: address, CONF_NAME: DEFAULT_NAME},
                )
        return self.async_show_form(
            step_id="manual",
            data_schema=vol.Schema({vol.Required(CONF_ADDRESS): str}),
            errors=errors,
        )

    def _create(self, info: BluetoothServiceInfoBleak) -> ConfigFlowResult:
        return self.async_create_entry(
            title=_title(info),
            data={CONF_ADDRESS: info.address.upper(), CONF_NAME: _name(info)},
        )
