START TRANSACTION;
CREATE TABLE email_notifications (
    id uuid NOT NULL,
    event_id uuid NOT NULL,
    invoice_id uuid NOT NULL,
    customer_id uuid NOT NULL,
    notification_type integer NOT NULL,
    recipient_email character varying(320) NOT NULL,
    subject character varying(500) NOT NULL,
    body text NOT NULL,
    status integer NOT NULL DEFAULT 1,
    created_at timestamp with time zone NOT NULL,
    sent_at timestamp with time zone,
    attempt_count integer NOT NULL DEFAULT 0,
    next_attempt_at timestamp with time zone,
    last_error text,
    lock_id uuid,
    locked_until timestamp with time zone,
    CONSTRAINT "PK_email_notifications" PRIMARY KEY (id)
);

CREATE INDEX ix_email_notifications_pending ON email_notifications (status, next_attempt_at, locked_until, created_at);

CREATE UNIQUE INDEX ux_email_notifications_event_type ON email_notifications (event_id, notification_type);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261208152515_AddEmailNotifications', '9.0.4');

COMMIT;

