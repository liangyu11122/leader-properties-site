# Leader Properties Redesign Integration Notes

This prototype is a static frontend mockup because WordPress/Reapit theme access is not available yet.

Keep these live integrations when converting it into the production WordPress theme:

- Listings and search: Agentpoint/Reapit `agentpoint-realty` blocks and `wp-admin/admin-ajax.php`.
- Homepage search fields: `list`, `suburb[]`, `property_type[]`, `min_price`, `max_price`, `bedrooms`, `bathrooms`, `carspaces`.
- Property enquiry popup: hidden action `property_enquiry`, plus `property_id` and `user_id`.
- Agent enquiry popup: hidden action `ap_agent_enquiry`.
- Contact form: Gravity Forms form ID `3`, including first name, last name, email, phone and message.
- CRM-powered sections in the prototype are marked with `data-crm-slot`, for example `latest-properties`, `recent-sales`, `agent-directory`, `property-detail-template` and `gravity-form-3`.

Recommended production path:

1. Create a WordPress child theme or custom theme based on the existing Reapit Websites theme.
2. Keep the Agentpoint/Reapit plugin active and replace only template markup and CSS.
3. Map each `data-crm-slot` section to the corresponding WordPress block or PHP template output.
4. Test search, favourites, property enquiry, agent enquiry and Gravity Forms before launch.
