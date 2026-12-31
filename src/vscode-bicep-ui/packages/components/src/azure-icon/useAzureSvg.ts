// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

import type { FunctionComponent, SVGProps } from "react";

import { atom, useAtomValue, useSetAtom } from "jotai";
import { atomFamily } from "jotai-family";
import { useEffect } from "react";

type SvgComponent = FunctionComponent<SVGProps<SVGSVGElement>>;

const svgImportsByPath = import.meta.glob<SvgComponent>(`../../assets/azure-architecture-icons/**/*.svg`, {
  query: "react",
  import: "default",
});

const svgPathsByResourceType: Record<string, string> = {
  // Microsoft.Compute
  "Microsoft.Compute/availabilitySets": "compute/10025-icon-service-Availability-Sets",
  "Microsoft.Compute/disks": "compute/10032-icon-service-Disks",
  "Microsoft.Compute/virtualMachines": "compute/10021-icon-service-Virtual-Machine",
  "Microsoft.Compute/virtualMachineScaleSets": "compute/10034-icon-service-VM-Scale-Sets",
  "Microsoft.Compute/proximityPlacementGroups": "compute/10365-icon-service-Proximity-Placement-Groups",
  "Microsoft.Compute/diskEncryptionSets": "compute/00398-icon-service-Disk-Encryption-Sets",
  "Microsoft.ContainerService/managedClusters": "compute/10023-icon-service-Kubernetes-Services",
  "Microsoft.Compute/snapshots": "compute/10026-icon-service-Disks-Snapshots",
  "Microsoft.Batch/batchAccounts": "compute/10031-icon-service-Batch-Accounts",
  "Microsoft.Compute/images": "compute/10033-icon-service-Images",
  "Microsoft.Compute/galleries": "compute/10039-icon-service-Shared-Image-Galleries",
  "Microsoft.Compute/galleries/images": "compute/10037-icon-service-Image-Definitions",
  "Microsoft.Compute/galleries/images/versions": "compute/10038-icon-service-Image-Versions",
  "Microsoft.Compute/restorePointCollections": "compute/02818-icon-service-Restore-Points-Collections",
  "Microsoft.Compute/sshPublicKeys": "other/00412-icon-service-SSH-Keys",

  // Microsoft.ServiceFabric
  "Microsoft.ServiceFabric/clusters": "containers/10036-icon-service-Service-Fabric-Clusters",

  // Microsoft.RedHatOpenShift
  "Microsoft.RedHatOpenShift/openShiftClusters": "containers/03331-icon-service-Azure-Red-Hat-OpenShift",

  // Microsoft.SQL / Databases
  "Microsoft.Sql/servers": "databases/10132-icon-service-SQL-Server",
  "Microsoft.Sql/servers/databases": "databases/10130-icon-service-SQL-Database",
  "Microsoft.DocumentDB/databaseAccounts": "databases/10121-icon-service-Azure-Cosmos-DB",
  "Microsoft.DBforMySQL/flexibleServers": "databases/10122-icon-service-Azure-Database-MySQL-Server",
  "Microsoft.DBforMariaDB/servers": "databases/10123-icon-service-Azure-Database-MariaDB-Server",
  "Microsoft.SqlVirtualMachine/sqlVirtualMachines": "databases/10124-icon-service-Azure-SQL-VM",
  "Microsoft.DataFactory/factories": "databases/10126-icon-service-Data-Factory",
  "Microsoft.DBforPostgreSQL/flexibleServers": "databases/10131-icon-service-Azure-Database-PostgreSQL-Server",
  "Microsoft.DataMigration/services": "databases/10133-icon-service-Azure-Database-Migration-Services",
  "Microsoft.Sql/servers/elasticPools": "databases/10134-icon-service-SQL-Elastic-Pools",
  "Microsoft.Sql/managedInstances": "databases/10136-icon-service-SQL-Managed-Instance",
  "Microsoft.Sql/managedInstances/databases": "databases/10135-icon-service-Managed-Database",
  "Microsoft.Cache/redis": "databases/10137-icon-service-Cache-Redis",
  "Microsoft.Sql/instancePools": "databases/10139-icon-service-Instance-Pools",

  // Microsoft.Network
  "Microsoft.Network/dnsZones": "networking/10064-icon-service-DNS-Zones",
  "Microsoft.Network/loadBalancers": "networking/10062-icon-service-Load-Balancers",
  "Microsoft.Network/networkInterfaces": "networking/10080-icon-service-Network-Interfaces",
  "Microsoft.Network/networkSecurityGroups": "networking/10067-icon-service-Network-Security-Groups",
  "Microsoft.Network/publicIPAddresses": "networking/10069-icon-service-Public-IP-Addresses",
  "Microsoft.Network/virtualNetworkGateways": "networking/10063-icon-service-Virtual-Network-Gateways",
  "Microsoft.Network/virtualNetworks": "networking/10061-icon-service-Virtual-Networks",
  "Microsoft.Network/virtualNetworks/subnets": "custom/subnets",
  "Microsoft.Network/bastionHosts": "networking/02422-icon-service-Bastions",
  "Microsoft.Network/ipGroups": "networking/00701-icon-service-IP-Groups",
  "Microsoft.Network/privateEndpoints": "networking/00427-icon-service-Private-Link",
  "Microsoft.Network/privateLinkServices": "networking/01105-icon-service-Private-Link-Service",
  "Microsoft.Network/trafficManagerProfiles": "networking/10065-icon-service-Traffic-Manager-Profiles",
  "Microsoft.Network/networkWatchers": "networking/10066-icon-service-Network-Watcher",
  "Microsoft.Network/dnsResolvers": "networking/02882-icon-service-DNS-Private-Resolver",
  "Microsoft.Network/routeFilters": "networking/10071-icon-service-Route-Filters",
  "Microsoft.Network/ddosProtectionPlans": "networking/10072-icon-service-DDoS-Protection-Plans",
  "Microsoft.Network/frontDoors": "networking/10073-icon-service-Front-Doors",
  "Microsoft.Network/applicationGateways": "networking/10076-icon-service-Application-Gateways",
  "Microsoft.Network/localNetworkGateways": "networking/10077-icon-service-Local-Network-Gateways",
  "Microsoft.Network/expressRouteCircuits": "networking/10079-icon-service-ExpressRoute-Circuits",
  "Microsoft.Network/connections": "networking/10081-icon-service-Connections",
  "Microsoft.Network/routeTables": "networking/10082-icon-service-Route-Tables",
  "Microsoft.Network/azureFirewalls": "networking/10084-icon-service-Firewalls",
  "Microsoft.Network/serviceEndpointPolicies": "networking/10085-icon-service-Service-Endpoint-Policies",
  "Microsoft.Network/natGateways": "networking/10310-icon-service-NAT",
  "Microsoft.Network/virtualHubs": "networking/00860-icon-service-Virtual-WAN-Hub",
  "Microsoft.Network/virtualRouters": "networking/02496-icon-service-Virtual-Router",
  "Microsoft.Network/virtualWans": "networking/10353-icon-service-Virtual-WANs",
  "Microsoft.Network/firewallPolicies": "networking/10362-icon-service-Web-Application-Firewall-Policies(WAF)",
  "Microsoft.Network/publicIPPrefixes": "networking/10372-icon-service-Public-IP-Prefixes",
  "Microsoft.Network/applicationSecurityGroups": "security/10244-icon-service-Application-Security-Groups",

  // Microsoft.Resources
  "Microsoft.Resources/resourceGroups": "general/10007-icon-service-Resource-Groups",

  // Microsoft.Management
  "Microsoft.Management/managementGroups": "general/10011-icon-service-Management-Groups",

  // Microsoft.Portal
  "Microsoft.Portal/dashboards": "general/10015-icon-service-Dashboard",

  // Microsoft.KeyVault
  "Microsoft.KeyVault/vaults": "security/10245-icon-service-Key-Vaults",

  // Microsoft.Security
  "Microsoft.Security/securityConnectors": "security/10241-icon-service-Microsoft-Defender-for-Cloud",

  // Microsoft.SecurityInsights
  "Microsoft.SecurityInsights/onboardingStates": "security/10248-icon-service-Azure-Sentinel",

  // Microsoft.ManagedServices
  "Microsoft.ManagedServices/registrationDefinitions": "management/00471-icon-service-Azure-Lighthouse",

  // Microsoft.HybridCompute
  "Microsoft.HybridCompute/machines": "management/01710-icon-service-Arc-Machines",

  // Microsoft.Automation
  "Microsoft.Automation/automationAccounts": "management/00022-icon-service-Automation-Accounts",

  // Microsoft.Authorization
  "Microsoft.Authorization/policyDefinitions": "management/10316-icon-service-Policy",

  // Microsoft.Subscription
  "Microsoft.Subscription/aliases": "general/10002-icon-service-Subscriptions",

  // Microsoft.Storage
  "Microsoft.Storage/storageAccounts": "storage/10086-icon-service-Storage-Accounts",
  "Microsoft.Storage/storageAccounts/blobServices": "general/10780-icon-service-Blob-Block",
  "Microsoft.Storage/storageAccounts/fileServices": "general/10838-icon-service-Storage-Azure-Files",
  "Microsoft.Storage/storageAccounts/queueServices": "general/10840-icon-service-Storage-Queue",
  "Microsoft.Storage/storageAccounts/tableServices": "general/10841-icon-service-Table",
  "Microsoft.RecoveryServices/vaults": "storage/00017-icon-service-Recovery-Services-Vaults",
  "Microsoft.DataProtection/backupVaults": "other/02361-icon-service-Backup-Vault",
  "Microsoft.StorageSync/storageSyncServices": "storage/10093-icon-service-Storage-Sync-Services",
  "Microsoft.DataBox/jobs": "storage/10094-icon-service-Data-Box",
  "Microsoft.DataBoxEdge/dataBoxEdgeDevices": "storage/10095-icon-service-Data-Box-Edge",
  "Microsoft.ImportExport/jobs": "storage/10100-icon-service-Import-Export-Jobs",
  "Microsoft.NetApp/netAppAccounts": "storage/10096-icon-service-Azure-NetApp-Files",
  "Microsoft.DataShare/accounts": "storage/10098-icon-service-Data-Shares",

  // Microsoft.Web
  "Microsoft.Web/serverfarms": "app-services/00046-icon-service-App-Service-Plans",
  "Microsoft.Web/sites": "app-services/10035-icon-service-App-Services",
  "Microsoft.Web/certificates": "app-services/00049-icon-service-App-Service-Certificates",
  "Microsoft.Web/connections": "integration/10048-icon-service-API-Connections",
  "Microsoft.Web/customApis": "integration/10363-icon-service-Logic-Apps-Custom-Connector",
  "Microsoft.Web/domains": "app-services/00050-icon-service-App-Service-Domains",
  "Microsoft.Web/hostingEnvironments": "app-services/10047-icon-service-App-Service-Environments",
  "Microsoft.Web/staticSites": "web/01007-icon-service-Static-Apps",

  // Microsoft.Search
  "Microsoft.Search/searchServices": "app-services/10044-icon-service-Cognitive-Search",

  // Microsoft.AppConfiguration
  "Microsoft.AppConfiguration/configurationStores": "integration/10219-icon-service-App-Configuration",

  // Microsoft.EventGrid
  "Microsoft.EventGrid/domains": "integration/10215-icon-service-Event-Grid-Domains",
  "Microsoft.EventGrid/eventSubscriptions": "integration/10221-icon-service-Event-Grid-Subscriptions",
  "Microsoft.EventGrid/partnerNamespaces": "integration/02266-icon-service-Partner-Namespace",
  "Microsoft.EventGrid/partnerRegistrations": "integration/02265-icon-service-Partner-Registration",
  "Microsoft.EventGrid/partnerTopics": "integration/02072-icon-service-Partner-Topic",
  "Microsoft.EventGrid/systemTopics": "integration/02073-icon-service-System-Topic",
  "Microsoft.EventGrid/topics": "integration/10206-icon-service-Event-Grid-Topics",

  // Microsoft.Relay
  "Microsoft.Relay/namespaces": "integration/10209-icon-service-Relays",

  // Microsoft.SignalRService
  "Microsoft.SignalRService/SignalR": "web/10052-icon-service-SignalR",

  // Microsoft.AppPlatform
  "Microsoft.AppPlatform/Spring": "web/10370-icon-service-Azure-Spring-Apps",

  // Microsoft.ApiCenter
  "Microsoft.ApiCenter/services": "web/03291-icon-service-API-Center",

  // Microsoft.Communication
  "Microsoft.Communication/communicationServices": "other/00968-icon-service-Azure-Communication-Services",

  // Microsoft.NotificationHubs
  "Microsoft.NotificationHubs/namespaces": "iot/10045-icon-service-Notification-Hubs",

  // Microsoft.Devices
  "Microsoft.Devices/iotHubs": "iot/10182-icon-service-IoT-Hub",

  // Microsoft.IoTCentral
  "Microsoft.IoTCentral/iotApps": "iot/10184-icon-service-IoT-Central-Applications",

  // Microsoft.TimeSeriesInsights
  "Microsoft.TimeSeriesInsights/environments": "iot/10181-icon-service-Time-Series-Insights-Environments",

  // Microsoft.OperationalInsights
  "Microsoft.OperationalInsights/workspaces": "analytics/00009-icon-service-Log-Analytics-Workspaces",
  "Microsoft.OperationalInsights/queryPacks": "other/01085-icon-service-Log-Analytics-Query-Pack",

  // Microsoft.EventHub
  "Microsoft.EventHub/namespaces": "analytics/00039-icon-service-Event-Hubs",
  "Microsoft.EventHub/clusters": "analytics/10149-icon-service-Event-Hub-Clusters",

  // Microsoft.StreamAnalytics
  "Microsoft.StreamAnalytics/streamingjobs": "analytics/00042-icon-service-Stream-Analytics-Jobs",

  // Microsoft.Synapse
  "Microsoft.Synapse/workspaces": "analytics/00606-icon-service-Azure-Synapse-Analytics",

  // Microsoft.Databricks
  "Microsoft.Databricks/workspaces": "analytics/10787-icon-service-Azure-Databricks",

  // Microsoft.DataLakeAnalytics
  "Microsoft.DataLakeAnalytics/accounts": "analytics/10143-icon-service-Data-Lake-Analytics",

  // Microsoft.DataLakeStore
  "Microsoft.DataLakeStore/accounts": "analytics/10150-icon-service-Data-Lake-Store-Gen1",

  // Microsoft.Kusto
  "Microsoft.Kusto/clusters": "analytics/10145-icon-service-Azure-Data-Explorer-Clusters",

  // Microsoft.BotService
  "Microsoft.BotService/botServices": "ai/10165-icon-service-Bot-Services",

  // Microsoft.CognitiveServices
  "Microsoft.CognitiveServices/accounts": "ai/10162-icon-service-Cognitive-Services",

  // Microsoft.MachineLearningServices
  "Microsoft.MachineLearningServices/workspaces": "ai/10167-icon-service-Machine-Learning-Studio-Workspaces",

  // Microsoft.HDInsight
  "Microsoft.HDInsight/clusters": "analytics/10142-icon-service-HD-Insight-Clusters",

  // Microsoft.AnalysisServices
  "Microsoft.AnalysisServices/servers": "analytics/10148-icon-service-Analysis-Services",

  // Microsoft.Insights
  "Microsoft.Insights/components": "devops/00012-icon-service-Application-Insights",
  "Microsoft.Insights/alertRules": "monitor/00002-icon-service-Alerts",
  "Microsoft.Insights/autoscaleSettings": "monitor/10832-icon-service-Auto-Scale",
  "Microsoft.Insights/dataCollectionRules": "other/01857-icon-service-Data-Collection-Rules",
  "Microsoft.Insights/diagnosticSettings": "monitor/00008-icon-service-Diagnostics-Settings",
  "Microsoft.Insights/workbooks": "monitor/02189-icon-service-Azure-Workbooks",
  "Microsoft.Insights/webtests": "general/10850-icon-service-Web-Test",

  // Microsoft.Dashboard
  "Microsoft.Dashboard/grafana": "other/02905-icon-service-Azure-Managed-Grafana",

  // Microsoft.LoadTestService
  "Microsoft.LoadTestService/loadTests": "devops/02423-icon-service-Load-Testing",

  // Microsoft.DevTestLab
  "Microsoft.DevTestLab/labs": "devops/10264-icon-service-DevTest-Labs",

  // Microsoft.AAD
  "Microsoft.AAD/domainServices": "identity/10222-icon-service-Azure-AD-Domain-Services",

  // Microsoft.Logic
  "Microsoft.Logic/workflows": "iot/10201-icon-service-Logic-Apps",
  "Microsoft.Logic/integrationAccounts": "integration/10218-icon-service-Integration-Accounts",
  "Microsoft.Logic/integrationServiceEnvironments": "integration/00555-icon-service-Integration-Service-Environments",

  // Microsoft.AzureActiveDirectory
  "Microsoft.AzureActiveDirectory/b2cDirectories": "identity/10228-icon-service-Azure-AD-B2C",

  // Microsoft.ManagedIdentity
  "Microsoft.ManagedIdentity/userAssignedIdentities": "identity/10227-icon-service-Managed-Identities",

  // Microsoft.LabServices
  "Microsoft.LabServices/labAccounts": "devops/10265-icon-service-Lab-Services",

  // Microsoft.ApiManagement
  "Microsoft.ApiManagement/service": "app-services/10042-icon-service-API-Management-Services",

  // Microsoft.ServiceBus
  "Microsoft.ServiceBus/namespaces": "general/10836-icon-service-Service-Bus",

  // Microsoft.ContainerInstance
  "Microsoft.ContainerInstance/containerGroups": "containers/10104-icon-service-Container-Instances",

  // Microsoft.ContainerRegistry
  "Microsoft.ContainerRegistry/registries": "containers/10105-icon-service-Container-Registries",

  // Microsoft.App
  "Microsoft.App/containerApps": "containers/02884-icon-service-Worker-Container-App",
  "Microsoft.App/managedEnvironments": "containers/02989-icon-service-Container-App-Environments",

  // Microsoft.Cdn
  "Microsoft.Cdn/profiles": "app-services/00056-icon-service-CDN-Profiles",

  // Microsoft.Maintenance
  "Microsoft.Maintenance/maintenanceConfigurations": "compute/00195-icon-service-Maintenance-Configuration",

  // Microsoft.DesktopVirtualization
  "Microsoft.DesktopVirtualization/hostPools": "compute/00328-icon-service-Host-Pools",
  "Microsoft.DesktopVirtualization/applicationGroups": "compute/00329-icon-service-Application-Group",
  "Microsoft.DesktopVirtualization/workspaces": "compute/00330-icon-service-Workspaces",

  // Microsoft.OperationsManagement
  "Microsoft.OperationsManagement/solutions": "management/00021-icon-service-Solutions",

  // Microsoft.VisualStudio
  "Microsoft.VisualStudio/account": "devops/10261-icon-service-Azure-DevOps",

  // Microsoft.AzureArcData
  "Microsoft.AzureArcData/sqlServerInstances": "other/01850-icon-service-Arc-SQL-Server",

  // Microsoft.SaaS
  "Microsoft.SaaS/resources": "integration/10213-icon-service-Software-as-a-Service",

  // Microsoft.Solutions
  "Microsoft.Solutions/applicationDefinitions": "management/00027-icon-service-Service-Catalog-MAD",
  "Microsoft.Solutions/applications": "management/10313-icon-service-Managed-Applications-Center",

  // Microsoft.BillingBenefits
  "Microsoft.BillingBenefits/maccs": "other/03495-icon-service-Azure-Consumption-Commitment",

  // Microsoft.AlertsManagement
  "Microsoft.AlertsManagement/prometheusRuleGroups": "other/033112809-icon-service-promethus",

  // Module icon
  folder: "general/10802-icon-service-Folder-Blank",
};

// Build a case-insensitive lookup map (once at module load)
const lowercaseKeyMap = new Map(
  Object.entries(svgPathsByResourceType).map(([key, value]) => [key.toLowerCase(), value]),
);

async function importAzureSvg(resourceType: string): Promise<SvgComponent | undefined> {
  const svgPath = lowercaseKeyMap.get(resourceType) ?? "custom/resource";
  const svgImport = svgImportsByPath[`../../assets/azure-architecture-icons/${svgPath}.svg`];
  return svgImport();
}

type SvgCacheEntry =
  | { state: "idle" }
  | { state: "loading" }
  | { state: "loaded"; AzureSvg: SvgComponent | undefined }
  | { state: "error"; error: unknown };

const azureSvgAtomFamily = atomFamily((_resourceType: string) => atom<SvgCacheEntry>({ state: "idle" }));
const loadAzureSvgAtomFamily = atomFamily((resourceType: string) =>
  atom(null, (get, set) => {
    const svgAtom = azureSvgAtomFamily(resourceType);
    if (get(svgAtom).state !== "idle") {
      return;
    }

    set(svgAtom, { state: "loading" });
    void importAzureSvg(resourceType).then(
      (AzureSvg) => set(svgAtom, { state: "loaded", AzureSvg }),
      (error: unknown) => set(svgAtom, { state: "error", error }),
    );
  }),
);

export function useAzureSvg(resourceType: string) {
  const cacheKey = resourceType.toLowerCase();
  const result = useAtomValue(azureSvgAtomFamily(cacheKey));
  const loadAzureSvg = useSetAtom(loadAzureSvgAtomFamily(cacheKey));

  useEffect(() => {
    loadAzureSvg();
  }, [loadAzureSvg]);

  useEffect(() => {
    if (result.state === "error") {
      console.error(result.error);
    }
  }, [result]);

  return {
    loading: result.state === "idle" || result.state === "loading",
    AzureSvg: result.state === "loaded" ? result.AzureSvg : undefined,
  };
}
