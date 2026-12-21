# Application dashboards

Add your Grafana dashboard JSON files here. Give each dashboard a stable,
application-specific UID. The `ngb-` prefix belongs to the platform.
Grafana reads this directory every 30 seconds into **NGB Application**.
Use the data source UIDs `prometheus` and `tempo` for the bundled receiver.
