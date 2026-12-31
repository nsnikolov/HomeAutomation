export type Quality = 'fresh' | 'stale' | 'missing'
export type Metric =
  | 'pvPower' | 'householdPower' | 'gridAvailable' | 'batterySoc' | 'batteryPower'
  | 'voltage' | 'current' | 'activePower' | 'energy' | 'temperature'
  | 'humidity' | 'switchOn' | 'targetTemperature' | 'operatingMode'
  | 'gridVoltage' | 'gridFrequency' | 'gridImportPower' | 'pvVoltage' | 'pv1Voltage' | 'warningStatus'
  | 'acOutputVoltage' | 'inverterLoadPercent' | 'acChargingPower' | 'acInputPower'
  | 'pvEnergyToday' | 'outputEnergyToday' | 'batteryDischargedEnergyToday'
  | 'outdoorTemperature' | 'fanSpeed'
  | 'leavingWaterTemperature' | 'targetLeavingWaterTemperature' | 'heatingControlMode' | 'waterSetpointMode'
  | 'heatingWarning' | 'heatingEmergency'

export type Property = { id: number; name: string; timeZone: string; description?: string | null }
export type Room = { id: number; name: string }
export type ManagedRoom = { id: number; name: string; description: string | null; devices: number }
export type PropertyOverview = {
  id: number; name: string; description: string | null; timeZone: string; role: string; canManage: boolean; canDelete: boolean
  rooms: number; devices: number; installations: number; growattProfile: boolean | null
}
export type PropertyManagementView = { canCreate: boolean; properties: PropertyOverview[] }
export type PropertyDeletionImpact = {
  id: number; name: string; rooms: number; devices: number; installations: number; historicalDevices: number; members: number
  vaultProfiles: number; dashboardGroups: number; canDelete: boolean
}
export type DeviceAuditEntry = {
  id: number; occurredAt: string; actor: string; action: string; otherPropertyId: number | null; otherPropertyName: string | null
  detail: string | null
}
export type TransferableDevice = {
  deviceId: number; propertyId: number; propertyName: string; name: string; providerName: string; provider: string; model: string
  roomName: string | null
}
export type DeviceTransferImpact = {
  deviceId: number; name: string; provider: string; sourcePropertyId: number; sourcePropertyName: string; destinationPropertyId: number
  destinationPropertyName: string; currentRoom: string | null; openLogicalAssignments: number; blocked: string | null
}
export type Reading = {
  metric: Metric
  unit: string | null
  observedAt: string | null
  number: number | null
  flag: boolean | null
  code: string | null
  quality: Quality
}

export type Device = {
  id: number
  roomId: number | null
  name: string
  kind: string
  manufacturer: string
  model: string
  connectivity: 'online' | 'offline' | 'unknown'
  faultCode: string | null
  lastContactAt: string | null
  quality: Quality
  /** Name reported by the provider; differs from name when a custom name is set. */
  providerName?: string | null
  provider?: string | null
  customName?: boolean
  /** Application availability from recent evidence: the primary status. `connectivity` is its three-value form. */
  availability?: Availability
  availabilityBasis?: 'recentReading' | 'providerOnline' | 'providerOffline' | 'noRecentEvidence' | 'noEvidence'
  /** What the provider itself reported, kept as diagnostic information. */
  reportedConnectivity?: 'online' | 'offline' | 'unknown'
  reportedAt?: string | null
  latestReadingAt?: string | null
  availabilityWindowSeconds?: number
  /** Growatt inverters: PV generation per PV input. */
  pvInputs?: PvInputState[] | null
  endpoints: {
    id: number
    name: string
    capabilities: { code: string; access: 'readOnly' | 'unsupported' }[]
    measurements: Reading[]
  }[]
}

export type Availability = 'online' | 'stale' | 'offline' | 'unknown'
export type PvInputState = {
  endpointId: number; state: 'generating' | 'notGenerating' | 'unknown'
  reason: 'noReading' | 'invalid' | 'stale' | 'noVoltage' | 'aboveThreshold' | 'heldBetweenThresholds' | 'belowThreshold' | 'noPriorState'
  rawWatts: number | null; displayWatts: number | null
}
export type InstallationValue = {
  slot: 'pvPower' | 'consumption' | 'gridSupply' | 'acInput'; basis: 'installation' | 'inverters'
  state: 'available' | 'partial' | 'stale' | 'unavailable'; number: number | null; unit: string | null
  text: 'present' | 'absent' | 'unknown' | null; observedAt: string | null; used: number; expected: number; reason: string | null
}

export type PropertyState = {
  devices: Device[]
  installation: Reading[]
  alerts: { deviceId: number; deviceName: string; code: string; occurredAt: string }[]
  /** Growatt only: installation values derived from the inverters' latest readings. */
  solar?: InstallationValue[] | null
}

export type Point = Omit<Reading, 'metric' | 'unit' | 'quality'> & { observedAt: string }
export type Health = { database: string; simulator: string; lastSuccess: string | null; pollSeconds: number }
export type GrowattState = { status: string; lastSuccess: string | null; data: PropertyState | null }

export type EwelinkRelayOutcome = { id: string; status: 'pending' | 'confirmed' | 'failed' | 'unverified'; open: boolean }
export type EwelinkDevice = {
  id: string; name: string; model: string; roomId: number | null; connectivity: Device['connectivity']
  seenAt: string; quality: Quality; hasRelay: boolean; relay: boolean | null; relayAt: string | null; relayQuality: Quality
  measurements?: Reading[]
  supportedMetrics?: Metric[]
  socketMetrics?: Metric[]
  serverReceivedMetrics?: Metric[]
  observedRelay?: boolean | null; observedRelayAt?: string | null; observedRelayQuality?: Quality
  electricalReporting?: { status: 'waitingForActivation' | 'awaitingReport' | 'receivingReports' | 'activationRejected' | 'activationUnconfirmed' | 'scheduledCollection' | 'deviceUnavailable'; providerCode?: number | null } | null
  canWriteRelay?: boolean; requiresRelayConfirmation?: boolean; relayCommand?: EwelinkRelayOutcome | null
  relayControlStatus?: 'enabled' | 'deviceDisabled' | 'globalDisabled' | 'awaitingDiscovery' | 'unsupported' | null
  /** The provider-neutral device row (device settings), once telemetry has registered it in this property. */
  deviceId?: number | null
  /** The hardware and protocol allow manual relay writes (independent of who may send them). */
  relayCapable?: boolean
  /** Presentation kind from the device settings or derived from the model, for example boiler or relay. */
  icon?: string | null
  /** Today's stored energy (property-local day), recomputed about every 15 minutes from stored telemetry. */
  todayEnergy?: DeviceEnergyDay | null
  /** The eWeLink account operator may run the manual hundredDaysKwh probe on this owned UIID 5/32 meter. */
  canProbeEnergyHistory?: boolean
}
/** One manual hundredDaysKwh probe. Dates assume that index 0 is today in Europe/Sofia. Nothing of it is stored. */
export type EwelinkEnergyHistoryProbe = {
  status: 'ok' | 'deviceUnavailable' | 'rejected' | 'timeout' | 'noData' | 'busy' | 'invalidData'
  providerCode: number | null; raw: string | null; length: number | null
  days: { index: number; date: string; group: string; kwh: number }[]
  last7Kwh: number | null; last30Kwh: number | null; last100Kwh: number | null
  decodeError: string | null; dateRule: string; deviceTimeZone: number | null; requestedAt: string
  /** Sum of the closed days (index 1 onward); archived: the closed days were stored as measured. */
  closedKwh?: number | null; archived?: boolean
}
/** measured = the relay's own daily history (closed days) or a device energy counter; estimated = active power integrated over covered time (coverage of the elapsed day). */
export type DeviceEnergyDay = {
  deviceId: number; date: string; source: 'measured' | 'estimated' | 'none'; kwh: number | null
  status: 'measured' | 'estimated' | 'incomplete' | 'noData'; coverage: number; coveredSeconds: number; elapsedSeconds: number
  dayStart: string; dayEnd: string; computedAt: string
}
export type EwelinkState = {
  status: string; manage: boolean; lastSuccess: string | null; nextSync: string | null; lastAttempt?: string | null
  devices: EwelinkDevice[]; unassigned: EwelinkDevice[]
  canViewLiveElectrical?: boolean
  /** The viewer is an Owner of the property and may change command confirmation. */
  canConfigureConfirmation?: boolean
}

export type TuyaReading = {
  code: string; metric: Metric; unit: string | null; number: number | null; flag: boolean | null
  reportedAt: string | null; quality: Quality
}
export type TuyaDevice = {
  id: string; name: string; model: string; roomId: number | null; connectivity: Device['connectivity']
  receivedAt: string; quality: Quality; specificationsAvailable: boolean; readings: TuyaReading[]
}
export type TuyaState = {
  status: string; manage: boolean; lastSuccess: string | null; nextSync: string | null; providerCode: number | null
  devices: TuyaDevice[]; unassigned: TuyaDevice[]
}

export type DevicePageKey = 'dashboard' | 'devices' | 'growatt' | 'daikin' | 'ewelink' | 'tuya'
export type DevicePreferences = { order: Record<string, string[]>; hidden: string[] }
export type SensorPeriod = '24h' | '7d' | '30d'
export type SensorHistory = {
  from: string; to: string; pollSeconds: number
  series: { code: string; metric: 'temperature' | 'humidity'; unit: string; points: Point[]; truncated: boolean }[]
}

export type DaikinRange = { min: number; max: number; step: number }
export type DaikinOutcome = { id: string; operation: string; value: string; status: string; updatedAt: string }
export type DaikinDevice = {
  id: string; name: string; model: string; roomId: number | null; connectivity: Device['connectivity']
  observedAt: string; sourceAt: string | null; quality: Quality; providerReceivedAt?: string | null
  /** Where the shown values came from: the ONECTA cloud or the local LAN adapter (`daikin-local`), when it was read and why. */
  readingSource?: 'cloud' | 'local'; readingAt?: string | null; readingNote?: string | null; offlineSince?: string | null
  power: string | null; mode: string | null; indoor: number | null; outdoor: number | null; target: number | null
  humidity: number | null; fan: number | null; fanMode: string | null; fault: string | null
  controls: {
    power: string[]; modes: string[]; temperature: DaikinRange | null; fan: DaikinRange | null
    /** Writable fanSpeed.currentMode values (auto, quiet, fixed) for the current operating mode; absent in older responses. */
    fanModes?: string[] | null
  }
  command: DaikinOutcome | null
  openCommands?: DaikinOutcome[]
  equipment: 'unknown' | 'airConditioner' | 'heatPump'
  water: {
    leaving: number | null; target: number | null; targetRange: DaikinRange | null
    controlMode: string | null; setpointMode: string | null; warning: boolean | null; emergency: boolean | null
    providerUnit: string | null; targetAdvertisedWritable: boolean | null
  } | null
}
/** One bar of stored heat-pump energy; times are property-local wall clock (no offset) plus the exact UTC instants. */
export type HeatPumpEnergyPoint = {
  localStart: string; localEnd: string; startUtc: string; endUtc: string
  electricalKwh: number | null; heatKwh: number | null; cop: number | null; preliminary: boolean
}
export type HeatPumpEnergyResolution = '2h' | 'day' | 'week'
export type HeatPumpEnergyView = {
  resolution: HeatPumpEnergyResolution; timeZone: string; from: string; to: string; heatAvailable: boolean
  points: HeatPumpEnergyPoint[]
  totals: { electricalKwh: number | null; heatKwh: number | null; cop: number | null; preliminary: boolean }
  sourceAt: string | null
  raw?: { kind: string; array: 'd' | 'w' | 'm'; buckets: { index: number; localStart: string; localEnd: string; value: number | null }[] }[] | null
  consumptionKeys?: string[] | null
}
export type DaikinWaterHistory = { pollSeconds: number; series: { metric: Metric; points: Point[] }[] }
export type DaikinState = {
  status: string; lastSuccess: string | null; manage: boolean; writes: boolean
  devices: DaikinDevice[]; unassigned: DaikinDevice[]
}
export type DashboardTileVariant = 'value' | 'sum' | 'valueTarget' | 'status'
export type DashboardTileSize = 'small' | 'wide' | 'large'
/** An extra sensor of a sum (all summands) or value-with-target tile (the target), with an optional short label such as “M”. */
export type DashboardTilePart = { sourceKey: string; label: string | null }
/** One dashboard tile. Older layouts without variant, size or parts read as small single-value tiles. */
export type DashboardValue = {
  id: string; sourceKey: string; label: string | null; colorMode?: 'automatic' | 'fixed'; customColor?: string | null
  variant?: DashboardTileVariant | null; size?: DashboardTileSize | null; parts?: DashboardTilePart[] | null
}
export type DashboardWidget = {
  id: string; title: string; mode: 'compact' | 'detailed'; navigationSource: string | null; values: DashboardValue[]
  width?: number; measurementColumns?: number
}
export type DashboardGroup = { id: string; title: string; hidden: boolean; collapsed: boolean; widgets: DashboardWidget[] }
export type DashboardReading = {
  number: number | null; flag: boolean | null; code: string | null; observedAt: string
  provenance: 'provider' | 'serverReceived' | 'simulated'
}
export type DashboardSource = {
  key: string; provider: 'growatt' | 'daikin' | 'ewelink' | 'tuya' | 'simulator' | 'logical'
  deviceId: string; deviceName: string; channel: string | null; metric: Metric; unit: string | null
  route: string; reading: DashboardReading | null
  status?: 'unsupported' | 'unassigned' | 'ambiguous' | 'archived' | null; physicalProvider?: string | null
  /** 'Offline' when the device is offline by the shared availability rule; its values are then shown muted. */
  availability?: 'Offline' | null; offlineSince?: string | null
}
export type LogicalAssignment = {
  id: number; channelKey: string; deviceId: number; deviceName: string; provider: string; manufacturer: string; model: string
  endpointId: number | null; endpointName: string | null; validFrom: string; validTo: string | null; assignedBy: string
  assignedAt: string; reason: string | null; capabilities: string[]
}
export type LogicalDevice = {
  id: number; name: string; kind: string; roomId: number | null; description: string | null; createdAt: string; updatedAt: string
  archivedAt: string | null; current: LogicalAssignment[]; previous: LogicalAssignment[]; metrics?: LogicalMetric[] | null
  creation?: LogicalCreation
}
export type LogicalDeviceList = { canManage: boolean; devices: LogicalDevice[] }
export type MetricAggregation = 'gauge' | 'boolean' | 'status' | 'dailyResetCounter' | 'cumulativeCounter'
export type LogicalMetric = { channelKey: string; metric: Metric; unit: string | null; aggregation: MetricAggregation; current: boolean }
export type HistoryQuality = 'complete' | 'incomplete' | 'noData' | 'notAggregated'
export type HistoryEnergy = {
  /** providerDaily: a daily total measured by the device itself (the eWeLink relays' archive), daily buckets only. */
  status: 'measured' | 'estimated' | 'incomplete' | 'noData'; basis: 'counter' | 'powerIntegration' | 'providerDaily'
  wh: number | null; positiveWh: number | null; negativeWh: number | null
}
export type HistoryBucket = {
  start: string; end: string; date: string | null; durationSeconds: number; quality: HistoryQuality; coverage: number
  coveredSeconds: number; sampleCount: number; minimum: number | null; maximum: number | null; average: number | null
  mean: number | null; firstObservedAt: string | null; lastObservedAt: string | null; lastValue: number | null
  onSeconds: number | null; transitions: number | null; energy: HistoryEnergy | null; provisional: boolean; flags: string[]
  seriesIds?: number[] | null
  /** Power at daily resolution: the device's measured daily total, beside the estimate and never added to it. */
  dailyMeasured?: HistoryEnergy | null
}
export type HistoryDailySummary = { wh: number | null; measuredDays: number; missingDays: number }
export type LogicalHistorySegment = {
  assignmentId: number; deviceId: number; deviceName: string; endpointId: number | null; from: string; to: string | null
  status: 'available' | 'unsupported' | 'ambiguous'; seriesId: number | null; source: string | null
  alternativeSeriesIds: number[]; maximumHoldSeconds?: number | null
  /** Every stream of this metric on the segment's endpoint, preferred first (for example `daikin`, `daikin-local`). */
  sources?: string[] | null
}
export type LogicalRawPoint = {
  observedAt: string; receivedAt: string; number: number | null; flag: boolean | null; code: string | null
  timestampSource: string; seriesId: number; assignmentId: number
}
export type LogicalHistory = {
  logicalDeviceId: number; name: string; channelKey: string; metric: Metric; unit: string | null; aggregation: MetricAggregation
  resolution: 'raw' | 'hour' | 'day'; from: string; to: string; timeZone: string; incompleteBelowCoverage: number
  segments: LogicalHistorySegment[]; points: LogicalRawPoint[] | null; buckets: HistoryBucket[] | null; nextAfter: string | null
  /** The measurement exists only per day (measured daily totals): hourly and raw views have nothing to show. */
  dailyOnly?: boolean; daily?: HistoryDailySummary | null
}
export type ReplacementCandidate = {
  deviceId: number; name: string; provider: string; manufacturer: string; model: string; kind: string; roomId: number | null
  endpoints: { id: number; name: string; capabilities: string[] }[]; capabilities: string[]; shared: string[]; missing: string[]
  added: string[]; compatible: boolean; requiresEndpoint: boolean; assignedLogicalDeviceId: number | null
  assignedLogicalDeviceName: string | null; current: boolean; assignedLogicalCreation?: LogicalCreation | null
}
export type ReplaceDeviceRequest = {
  channelKey: string; expectedAssignmentId: number; deviceId: number; endpointId: number | null; effectiveAt: string
  reason: string | null; acceptMissingCapabilities: boolean
} & ReleaseOptions
/** Explicitly ends another logical device's use of the hardware at the effective time. */
export type ReleaseOptions = { releaseFrom?: number | null; acceptReleasedHistory?: boolean; archiveReleased?: boolean }
export type AssignDeviceRequest = {
  channelKey: string; deviceId: number; endpointId: number | null; effectiveAt: string | null; reason: string | null
} & ReleaseOptions
export type LogicalCreation = 'manual' | 'initialized' | 'automatic'
export type LogicalDeviceInput = { name: string; kind: string; roomId: number | null; description: string | null }
export type PhysicalDevice = {
  id: number; name: string; provider: string; manufacturer: string; model: string; kind: string; roomId: number | null
  capabilities: string[]; endpoints: { id: number; name: string; capabilities: string[] }[]; requiresEndpoint: boolean
  logicalDeviceId: number | null; logicalDeviceName: string | null; logicalCreation: LogicalCreation | null; everAssigned: boolean
}
export type PhysicalDeviceList = { canManage: boolean; devices: PhysicalDevice[] }
export type ReleasePreview = {
  logicalDeviceId: number; name: string; creation: LogicalCreation; channels: string[]; readings: number
  firstReading: string | null; lastReading: string | null; leavesUnassigned: boolean; hasOtherHardwareHistory: boolean
  dashboardReferences: number
}
export type LogicalBindingReview = {
  revision: string
  proposals: { valueId: string; widgetTitle: string; sourceKey: string; logicalKey: string; logicalName: string; metric: Metric }[]
  skipped: { valueId: string; sourceKey: string; reason: string }[]
}
export type DashboardSnapshot = { revision: string; canEdit: boolean; groups: DashboardGroup[]; sources: DashboardSource[] }
export type ProviderConfigurationView = {
  provider: string; revision: number; pollSeconds: number; minimumPollSeconds: number
  maximumPollSeconds: number; pollStepSeconds: number; credentials: Record<string, boolean>
  identifiers: Record<string, string | null>; pendingIdentifierConversion: string[]
  /** Daikin, eWeLink and Tuya use one installation-wide account configured in the global scope. */
  installationWide?: boolean
  /** Presence of the global profile, reported on property views only. Values are never included. */
  global?: { revision: number; credentials: Record<string, boolean>; identifiers: Record<string, boolean> } | null
}
export type ConfigurationView = {
  canEdit: boolean; keyAvailable: boolean; requiresHttps?: boolean; providers: ProviderConfigurationView[]
}
/** Local Daikin (LAN) settings of a property: ordinary settings, no secrets. */
export type DaikinLocalDevice = { host: string; deviceId: number }
export type DaikinLocalSettings = {
  canEdit: boolean; revision: number; enabled: boolean; pollSeconds: number
  devices: (DaikinLocalDevice & { state: string | null; lastSuccessAt: string | null })[]
  candidates: { deviceId: number; name: string }[]
  /** profile: this property's saved profile; configuration: the installation configuration before import; none. */
  source: 'profile' | 'configuration' | 'none'
  /** DaikinLocal:Enabled=false in the installation configuration keeps the source off whatever is saved here. */
  disabledByInstallation: boolean
  minimumPollSeconds: number; maximumPollSeconds: number
}
export type DaikinLocalSettingsUpdate = { revision: number; enabled: boolean; pollSeconds: number; devices: DaikinLocalDevice[] }
export type ProviderConfigurationUpdate = {
  revision: number; pollSeconds: number; replacements: Record<string, string>; remove: string[]
  identifiers?: Record<string, string>
}
