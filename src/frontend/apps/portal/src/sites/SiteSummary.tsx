import { intlLocale, useTranslation } from "@karry/i18n";
import { Facts } from "../shell/Facts";
import { countries, type Site } from "./api";
import { MapPicker, type Ring } from "./MapPicker";

/** A site as read by someone who cannot change it: its fields, then where it is on the map (UI review W-11). */
export function SiteSummary({ site }: { site: Site }) {
  const { t, i18n } = useTranslation();
  const { address } = site;
  const country = countries(intlLocale(i18n.language)).find((option) => option.value === address.country)?.label ?? address.country;
  // The API answers a closed ring; the map takes the open one.
  const ring: Ring = (site.boundary?.coordinates[0] ?? []).map((point) => [Number(point[0]), Number(point[1])] as [number, number]).slice(0, -1);
  const unchanged = () => undefined;

  return (
    <Facts title={t("portal.sites.details")} facts={[
      { label: t("portal.sites.code"), value: site.code, asWritten: true },
      { label: t("portal.sites.name"), value: site.name, asWritten: true },
      { label: t("portal.sites.type"), value: t(`portal.sites.type.${site.type}`) },
      { label: t("portal.sites.currency"), value: site.currency ?? t("portal.sites.companyCurrency") },
      { label: t("portal.sites.addressLine"), value: address.line, asWritten: true },
      { label: t("portal.sites.city"), value: address.city, asWritten: true },
      { label: t("portal.sites.region"), value: address.region, asWritten: true },
      { label: t("portal.sites.postalCode"), value: address.postalCode, asWritten: true },
      { label: t("portal.sites.country"), value: country },
      { label: t("portal.sites.timeZone"), value: site.timeZone, asWritten: true },
    ]}>
      <MapPicker location={{ latitude: Number(site.location.latitude), longitude: Number(site.location.longitude) }} boundary={ring}
        editable={false} onLocation={unchanged} onBoundary={unchanged} />
    </Facts>
  );
}
