FROM alpine:3.20
RUN apk add --no-cache samba
COPY entry.sh /entry.sh
RUN chmod +x /entry.sh
EXPOSE 445
ENTRYPOINT ["/entry.sh"]
